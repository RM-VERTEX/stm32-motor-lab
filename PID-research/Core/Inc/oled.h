#ifndef OLED_H
#define OLED_H

#include <stdbool.h>

/*
 * SSD1306，128 x 64，软件 I2C。PB6 接 SCK，PB7 接 SDA。
 * 两脚在 CubeMX 中设为开漏输出、初始高电平，需有外部上拉。
 * 地址自动尝试 0x3C、0x3D，一般不用改。换引脚请保留 OLED_SCK、
 * OLED_SDA 标签。换屏幕型号或分辨率时需要核对 oled.c 的初始化和布局。
 */

/* 屏幕上电稳定、MX_GPIO_Init 完成后调用一次，电机停机时才初始化。
 * true 表示屏幕应答且初始化成功，false 表示总线或应答异常。 */
bool oledInit(void);

/* 在主循环中调用，建议每 100 ms 刷新一次，可改刷新间隔。
 * wheelRpm 为轮速大小，单位转/分，范围 0 到 9999。
 * speedValid 为 false 或轮速超出显示范围时，显示 --。
 * pwmPercent 为当前实际下发的占空比百分数，范围 0 到 100。
 * 返回 false 表示未初始化、占空比越界或通信异常。通信异常后需重新初始化。
 * 此函数只显示数据，不控制电机，不要放进串口中断。 */
bool oledShow(int wheelRpm, bool speedValid, int pwmPercent);

#endif
