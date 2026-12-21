#include "main.h"
#include "tim.h"
#include "motor.h"

volatile MotorState motorState = motorOff;
volatile int pwm;
static volatile int requestedPwm;
static volatile bool driveReady;
static bool initialized;
static volatile bool watchdogStarted;
static uint32_t lastRefresh, lastStep;

/* PWM2 高有效，计数 0..1999。占空比 0% 对应 2000，25% 对应 1500。 */
static uint32_t compareFor(int percent)
{
    return 2000 - 20 * percent;
}

void motorStop(MotorState reason)
{
    uint32_t mask = __get_PRIMASK();
    __disable_irq();
    driveReady = false;
    requestedPwm = 0;
    __HAL_RCC_GPIOA_CLK_ENABLE();
    GPIOA->BRR = GPIO_PIN_1;
    GPIOA->CRL = (GPIOA->CRL & ~(GPIO_CRL_MODE1 | GPIO_CRL_CNF1)) | GPIO_CRL_MODE1_1;
    if (RCC->APB1ENR & RCC_APB1ENR_TIM2EN) {
        TIM2->CCER &= ~TIM_CCER_CC2E;
        TIM2->CR1 &= ~TIM_CR1_CEN;
        TIM2->CCR2 = compareFor(0);
    }
    pwm = 0;
    motorState = (reason == motorTimerError || reason == motorOff) ? reason : motorCancelled;
    __set_PRIMASK(mask);
}

static bool timerOk(bool running)
{
    /* PA1 应是 2 MHz 复用推挽，PA2 保持低。计数器和通道必须同时启停。 */
    if (!(RCC->APB1ENR & RCC_APB1ENR_TIM2EN) ||
        (GPIOA->CRL & (GPIO_CRL_MODE1 | GPIO_CRL_CNF1)) !=
            (GPIO_CRL_MODE1_1 | GPIO_CRL_CNF1_1) ||
        (GPIOA->ODR & DIR_Pin)) return false;

    return (TIM2->CR1 & (TIM_CR1_CEN | TIM_CR1_DIR | TIM_CR1_CMS | TIM_CR1_OPM)) ==
               (running ? TIM_CR1_CEN : 0) &&
           (TIM2->CCER & TIM_CCER_CC2E) == (running ? TIM_CCER_CC2E : 0) &&
           TIM2->ARR == 1999 && TIM2->PSC == 0 &&
           (TIM2->CCMR1 & (TIM_CCMR1_OC2M | TIM_CCMR1_OC2PE)) ==
               (TIM_CCMR1_OC2M | TIM_CCMR1_OC2PE) &&
           !(TIM2->CCER & TIM_CCER_CC2P) &&
           !(RCC->CFGR & (RCC_CFGR_SWS | RCC_CFGR_HPRE | RCC_CFGR_PPRE1)) &&
           !(AFIO->MAPR & AFIO_MAPR_TIM2_REMAP);
}

/* 程序挂起时用独立看门狗停止输出。看门狗复位后保持停机。 */
static void startWatchdog(void)
{
    IWDG->KR = 0xCCCC;
    IWDG->KR = 0x5555;
    IWDG->PR = 2;
    IWDG->RLR = 300;
    IWDG->KR = 0xAAAA;
    watchdogStarted = true;
}

void motorService(void)
{
    uint32_t now = HAL_GetTick();
    if (watchdogStarted && now != lastRefresh) {
        IWDG->KR = 0xAAAA;
        lastRefresh = now;
    }
}

bool motorSetPwm(int percent)
{
    if (!driveReady) return false;
    if (percent < 0 || percent > maxPwmPercent) {
        motorStop(motorCancelled);
        return false;
    }
    requestedPwm = percent;
    return true;
}

void motorInit(void)
{
    if (initialized) return;
    initialized = true;
    uint32_t resetFlags = RCC->CSR;
    __HAL_RCC_CLEAR_RESET_FLAGS();
    HAL_GPIO_WritePin(DIR_GPIO_Port, DIR_Pin, GPIO_PIN_RESET);
    if (!hardwareChecked || (resetFlags & (RCC_CSR_IWDGRSTF | RCC_CSR_WWDGRSTF))) {
        motorStop(motorOff);
        return;
    }

    if (!timerOk(false) || TIM2->CCR2 != compareFor(0)) {
        motorStop(motorTimerError);
        return;
    }
    lastStep = HAL_GetTick();
    driveReady = true;
    motorSetPwm(targetPwm);
}

/* 只使用请求的占空比。编码器、OLED 和调试器均不参与电机控制。 */
void motorTick(void)
{
    if (!driveReady) return;
    int target = requestedPwm;
    if (target < 0 || target > maxPwmPercent) {
        motorStop(motorCancelled);
        return;
    }
    if (motorState == motorOff) {
        if (target == 0) return;
        if (!timerOk(false) || TIM2->CCR2 != compareFor(0)) {
            motorStop(motorTimerError);
            return;
        }
        if (!watchdogStarted) startWatchdog();
        if (HAL_TIM_PWM_Start(&htim2, TIM_CHANNEL_2) != HAL_OK) {
            motorStop(motorTimerError);
            return;
        }
        lastStep = HAL_GetTick();
        motorState = motorRunning;
    }

    if (motorState != motorRunning || !timerOk(true) ||
        pwm < 0 || pwm > maxPwmPercent || TIM2->CCR2 != compareFor(pwm)) {
        motorStop(motorTimerError);
        return;
    }
    if (target == 0) {
        TIM2->CCR2 = compareFor(0);
        if (HAL_TIM_PWM_Stop(&htim2, TIM_CHANNEL_2) != HAL_OK) {
            motorStop(motorTimerError);
            return;
        }
        TIM2->EGR = TIM_EGR_UG;
        pwm = 0;
        motorState = motorOff;
        return;
    }

    /* 每 10 毫秒变化一个百分点，到达目标后持续输出。 */
    uint32_t now = HAL_GetTick();
    if (pwm == target || now - lastStep < 10) return;
    lastStep = now;
    pwm += (pwm < target) ? 1 : -1;
    TIM2->CCR2 = compareFor(pwm);
}
