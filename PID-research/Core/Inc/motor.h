#ifndef CAR_MOTOR_H
#define CAR_MOTOR_H

#include <stdbool.h>

/* 左电机开环。PA1 是 PWM，PA2 是方向，改完保存、编译、烧录。 */
#ifdef ENCODER_PUSH_TEST
#define targetPwm 0
#define hardwareChecked 0
#else
#define targetPwm 10       /* 改这里：整数百分比。0 停止，25 表示 25%，范围 0 到 60。 */
#define hardwareChecked 1  /* 0 禁驱只测速，1 允许启动。更换电源或驱动板后先设 0 核实硬件。 */

#endif
/* 12 V 供电按电机额定 7.2 V 限制理想平均值，峰值仍约 12 V。
 * 这个上限不能限制堵转电流或温度。编码器只用于显示，卡住时必须立即切断动力。 */
#define maxPwmPercent (7200 * 100 / 12000)
#if targetPwm < 0 || targetPwm > maxPwmPercent
#error targetPwm_must_be_0_to_60_percent
#endif
#if hardwareChecked != 0 && hardwareChecked != 1
#error hardwareChecked_must_be_0_or_1
#endif

/* 以下是状态和接口，改占空比不用改这里。 */
typedef enum {
    motorOff = 0, motorRunning = 2, motorTimerError = 9, motorCancelled = 10
} MotorState;
extern volatile MotorState motorState; /* 只读。0 停止，2 运行，9 外设异常，10 取消。 */
extern volatile int pwm;               /* 只读。当前输出占空比，单位 %。 */

/* GPIO 和 TIM2 初始化后调用一次。上电和普通复位会自动应用 targetPwm。 */
void motorInit(void);

/* 可选：主循环内调用，例如 motorSetPwm(25)。0 停止，1 到 60 平滑调节。
 * true 已接收，false 未初始化、禁驱或故障。越界立即停机并返回 false。 */
bool motorSetPwm(int percent);

/* SysTick 每毫秒调用 motorTick，主循环持续调用 motorService。 */
void motorTick(void);
void motorService(void);

/* 紧急停止用 motorStop(motorCancelled)，会关断输出并锁定到下次初始化。 */
void motorStop(MotorState reason);
#endif
