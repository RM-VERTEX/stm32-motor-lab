#include "oled.h"
#include "main.h"
#include <string.h>

/* 使用 CubeMX 生成的开漏引脚。写 1 表示释放总线，由上拉电阻拉高。 */
#define clockHigh() (OLED_SCK_GPIO_Port->BSRR = OLED_SCK_Pin)
#define clockLow()  (OLED_SCK_GPIO_Port->BRR  = OLED_SCK_Pin)
#define dataHigh()  (OLED_SDA_GPIO_Port->BSRR = OLED_SDA_Pin)
#define dataLow()   (OLED_SDA_GPIO_Port->BRR  = OLED_SDA_Pin)
#define clockIsHigh() ((OLED_SCK_GPIO_Port->IDR & OLED_SCK_Pin) != 0)
#define dataIsHigh()  ((OLED_SDA_GPIO_Port->IDR & OLED_SDA_Pin) != 0)

static uint8_t address;
static bool ready;
static char oldSpeed[5], oldPwm[5];

/* 当前工程 HSI 8 MHz，8 个空指令约 1 微秒。整个通信过程允许串口中断。 */
static inline void busDelay(void)
{
    __NOP(); __NOP(); __NOP(); __NOP();
    __NOP(); __NOP(); __NOP(); __NOP();
}

static bool writeByte(uint8_t value)
{
    int bit;
    bool received;
    for (bit = 7; bit >= 0; bit--) {
        if (value & (1 << bit)) dataHigh();
        else dataLow();
        busDelay();
        clockHigh();
        busDelay();
        if (!clockIsHigh()) return false;
        clockLow();
    }
    /* 第九个时钟读取应答，线路卡住时立即退出。 */
    dataHigh();
    busDelay();
    clockHigh();
    busDelay();
    received = clockIsHigh() && !dataIsHigh();
    clockLow();
    return received;
}

/* control 为 0 时发送命令，为 0x40 时发送显示内容。 */
static bool sendBlock(uint8_t control, const uint8_t *bytes, int count)
{
    int i;
    bool ok;
    if (!clockIsHigh() || !dataIsHigh()) return false;
    dataLow();
    busDelay();
    clockLow();
    ok = writeByte(address << 1) && writeByte(control);
    for (i = 0; i < count && ok; i++) ok = writeByte(bytes[i]);

    clockLow();
    dataLow();
    busDelay();
    clockHigh();
    busDelay();
    dataHigh();
    busDelay();
    return ok && clockIsHigh() && dataIsHigh();
}

/* SSD1306 一页高 8 像素，横坐标以像素为单位。 */
static bool drawPage(int x, int page, const uint8_t *pixels, int width)
{
    uint8_t position[] = {0xB0 | page, x & 15, 0x10 | (x >> 4)};
    return sendBlock(0, position, 3) && sendBlock(0x40, pixels, width);
}

/* 只保留本界面使用的 5 x 7 字形，每个字节代表一列。 */
static const char symbols[] = "0123456789-spedwm%RPM ";
static const uint8_t font[][5] = {
    {62, 81, 73, 69, 62}, {0, 66, 127, 64, 0}, {66, 97, 81, 73, 70},
    {33, 65, 69, 75, 49}, {24, 20, 18, 127, 16}, {39, 69, 69, 69, 57},
    {60, 74, 73, 73, 48}, {1, 113, 9, 5, 3}, {54, 73, 73, 73, 54},
    {6, 73, 73, 41, 30}, {8, 8, 8, 8, 8},              /* 9 - */
    {72, 84, 84, 84, 32}, {124, 20, 20, 20, 8},        /* s p */
    {56, 84, 84, 84, 24}, {56, 68, 68, 72, 127},       /* e d */
    {60, 64, 48, 64, 60}, {124, 4, 24, 4, 120},        /* w m */
    {35, 19, 8, 100, 98}, {127, 9, 25, 41, 70},        /* % R */
    {127, 9, 9, 9, 6}, {127, 2, 12, 2, 127}, {0}       /* P M 空格 */
};

/* 标签和数字放大两倍。RPM 单位保留原始大小。 */
static bool drawText(int x, int page, const char *text, int scale)
{
    uint8_t top[60], bottom[60];
    int width = 0;
    while (*text) {
        const char *letter = strchr(symbols, *text++);
        int col;
        if (!letter || width + 6 * scale > 60) return false;
        for (col = 0; col < 6; col++) {
            uint8_t bits = col < 5 ? font[letter - symbols][col] : 0;
            if (scale == 1) {
                top[width++] = bits;
            } else {
                int row, tall = 0;
                for (row = 0; row < 7; row++) {
                    if (bits & (1 << row)) tall |= 3 << (2 * row);
                }
                top[width] = top[width + 1] = tall & 255;
                bottom[width] = bottom[width + 1] = tall >> 8;
                width += 2;
            }
        }
    }
    if (!drawPage(x, page, top, width)) return false;
    return scale == 1 || drawPage(x, page + 1, bottom, width);
}

/* 数字右对齐，保留前面未变的字符，减少刷新耗时。 */
static bool drawValue(int page, int value, char previous[5])
{
    char digits[5] = "    ";
    int first = 0, i = 3;
    if (value < 0) {
        digits[2] = digits[3] = '-';
    } else {
        do {
            digits[i--] = '0' + value % 10;
            value /= 10;
        } while (value > 0);
    }
    while (first < 4 && digits[first] == previous[first]) first++;
    if (first == 4) return true;
    if (!drawText(62 + first * 12, page, digits + first, 2)) return false;
    memcpy(previous, digits, sizeof digits);
    return true;
}

bool oledInit(void)
{
    static const uint8_t setup[] = {
        0xAE, 0xD5, 0x80, 0xA8, 63, 0xD3, 0, 0x40,  /* 关屏，64 行 */
        0x8D, 0x14, 0x20, 2, 0xA1, 0xC8, 0xDA, 0x12, /* 开电荷泵，页寻址 */
        0x81, 0x7F, 0xD9, 0xF1, 0xDB, 0x40, 0xA4, 0xA6
    };
    static const uint8_t blank[128] = {0};
    const uint8_t displayOn = 0xAF;
    int page;
    ready = false;
    address = 0x3C;
    if (!sendBlock(0, setup, sizeof setup)) {
        address = 0x3D;
        if (!sendBlock(0, setup, sizeof setup)) return false;
    }
    for (page = 0; page < 8; page++) {
        if (!drawPage(0, page, blank, 128)) return false;
    }
    if (!drawText(0, 1, "speed", 2) || !drawText(110, 2, "RPM", 1) ||
        !drawText(0, 5, "pwm", 2) || !drawText(110, 5, "%", 2)) return false;

    memset(oldSpeed, 0, sizeof oldSpeed);
    memset(oldPwm, 0, sizeof oldPwm);
    ready = sendBlock(0, &displayOn, 1);
    return ready;
}

bool oledShow(int wheelRpm, bool speedValid, int pwmPercent)
{
    if (!ready || pwmPercent < 0 || pwmPercent > 100) return false;
    if (!speedValid || wheelRpm < 0 || wheelRpm > 9999) wheelRpm = -1;
    ready = drawValue(1, wheelRpm, oldSpeed) && drawValue(5, pwmPercent, oldPwm);
    return ready;
}
