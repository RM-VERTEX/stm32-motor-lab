/* Included only by the two commissioning images. Never enable motor PWM here. */
#include "motor.h"
#if hardwareChecked || targetPwm || !encoderPushMode
#error Commissioning requires disabled motor and passive receiver
#endif

volatile uint32_t encoderSetupStatus;
static bool selectBaud(uint32_t baud)
{
    huart1.Init.BaudRate = baud;
    if (HAL_UART_Init(&huart1) != HAL_OK) return false;
    HAL_Delay(10);
    __HAL_UART_CLEAR_OREFLAG(&huart1);
    return true;
}

static bool request(uint8_t op, uint8_t reg, uint16_t arg)
{
    uint8_t msg[8] = {encoderId, op, 0, reg, arg >> 8, arg, 0, 0};
    uint16_t crc = modbusCrc(msg, 6);
    msg[6] = crc;
    msg[7] = crc >> 8;
    HAL_Delay(6);
    __HAL_UART_CLEAR_OREFLAG(&huart1);
    return HAL_UART_Transmit(&huart1, msg, sizeof msg, 40) == HAL_OK;
}

static bool checkReg(uint8_t reg, uint16_t expected)
{
    uint8_t data[7];
    if (!request(3, reg, 1) || HAL_UART_Receive(&huart1, data, 7, 80) != HAL_OK) return false;
    return data[0] == encoderId && data[1] == 3 && data[2] == 2 &&
        (data[3] * 256 + data[4]) == expected &&
        modbusCrc(data, 5) == data[5] + 256 * data[6];
}

static bool pollAngle(void)
{
    uint8_t data[9];
    uint32_t angle;
    return request(3, 0xD5, 2) && HAL_UART_Receive(&huart1, data, 9, 80) == HAL_OK &&
        decodeAngle(data, &angle);
}

/* A write echo cannot prove the new baud. Verify using fresh reads. */
static bool identify(uint32_t baud, uint16_t code)
{
    return selectBaud(baud) && pollAngle() && checkReg(0xD2, code) && checkReg(0xD7, 0);
}

static bool streaming(void)
{
    uint8_t packet[9] = {0};
    uint32_t start = HAL_GetTick(), last = 0, angle;
    unsigned good = 0;
    while (HAL_GetTick() - start < 250) {
        uint8_t b;
        if (HAL_UART_Receive(&huart1, &b, 1, 15) != HAL_OK) continue;
        for (int i=0; i<8; i++) packet[i] = packet[i+1];
        packet[8] = b;
        if (!decodeAngle(packet, &angle)) continue;
        uint32_t now = HAL_GetTick(), gap = now - last;
        good = (gap >= 8 && gap <= 12) ? good+1 : 1;
        if (good >= 10) return true;
        last = now;
    }
    return false;
}

static unsigned configureEncoder(void)
{
    HAL_Delay(450);
    if (!selectBaud(115200)) return 1;
    bool active = streaming();
#ifdef ENCODER_SETUP
    if (active) return 100;
    if (!identify(115200, 6)) {
        if (!identify(9600, 2)) return 2;
        if (!request(6, 0xD2, 6)) return 3;
        HAL_Delay(300);
        if (!identify(115200, 6)) return 4;
    }
    if (!request(6, 0xD7, 10)) return 5;
    HAL_Delay(150);
    if (!selectBaud(115200) || !streaming()) return 6;
    return 100;
#else
    if (active) {
        if (!request(6, 0xD7, 0)) return 7;
        HAL_Delay(250);
    }
    if (identify(9600, 2)) return 200;
    if (!identify(115200, 6)) return 8;
    if (!request(6, 0xD2, 2)) return 9;
    HAL_Delay(300);
    return identify(9600, 2) ? 200 : 10;
#endif
}
