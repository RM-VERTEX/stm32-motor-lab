#ifndef CAR_ENCODER_H
#define CAR_ENCODER_H

#include <stdbool.h>
#include <stdint.h>

/* 只读测速。JY-ME01 的 RX 接 PA9，TX 接 PA10。与 USART1 的设置一致。
 * 当前 9600、Modbus 问答，只读 0xD5 和 0xD6，不写编码器寄存器。 */
#if defined(ENCODER_PUSH_TEST) || defined(ENCODER_PUSH_RUN)
#define encoderBaud       115200
#define encoderPushMode   1
#else
#define encoderBaud       9600
#define encoderPushMode   0
#endif
#define encoderId         0      /* 从站地址 0..254，须与实物一致 */
#define encoderTeeth      30     /* 编码器端齿数，1..255 */
#define wheelTeeth        68     /* 车轮端齿数，1..255 */

/* 可调项。只影响车轮转速估算和显示，不读取或控制电机 PWM。
 * 方向为前进时编码器角度的变化方向。根据现有记录暂按递减估算。
 * 验证方法是断开动力后慢转车轮，避开 0°，观察 angleCount 的变化。
 * 本模型只估算每 10 ms 走 0..0.9 圈的单向运动，此范围不是安全转速。
 * 反向滑动、方向设错、内部更新周期不符或超范围时仍可能出现假速度。
 * speedValid 只表示通过本模型的检查，不能用作安全限速或闭环反馈。 */
#define encoderDirection  (-1)   /* -1 递减，+1 递增。不要根据 PWM 推算方向 */
#define filterStrength    3      /* 匀速显示平滑系数 1..8。1 不平滑，越大越稳、响应越慢 */

/* 查询周期与四帧模型配套。9600 下循环 25、25、30 ms。
 * 主控收帧时间不等于传感器取样时间，10 ms 内部更新步长是待验证的假设。
 * 不建议单独改动。若切换波特率，模块及 usart.c 也必须同步设置。 */
#if encoderBaud == 9600 && !encoderPushMode
#define queryIntervalMs   25
#define longIntervalMs    30
#define maxSampleGapMs    32
#elif encoderBaud == 115200 || (encoderBaud == 9600 && encoderPushMode)
#define queryIntervalMs   10
#define longIntervalMs    10
#define maxSampleGapMs    12
#else
#error Unsupported_encoder_baud
#endif
#if encoderTeeth < 1 || encoderTeeth > 255 || wheelTeeth < 1 || wheelTeeth > 255
#error Check_gear_teeth
#endif
#if encoderId < 0 || encoderId > 254 || (encoderPushMode != 0 && encoderPushMode != 1)
#error Check_encoder_settings
#endif
#if (encoderDirection != -1 && encoderDirection != 1) || filterStrength < 1 || filterStrength > 8
#error Check_encoder_direction_and_filter
#endif

/* 只读诊断。只有 speedValid 为真时才显示 speed，否则 OLED 显示 --。
 * 非零速度首次须连续三个四帧窗口相互验证。首帧后约 130 ms 可出数。
 * 同时读取多个字段时要像 main.c 一样短暂屏蔽中断，避免读取到两帧的数据。 */
typedef enum {
    speedCollecting,    /* 0 未集齐四帧，或尚未连续确认 */
    speedSteady,        /* 1 匀速或静止 */
    speedChanging,      /* 2 检测到连续加速或减速 */
    speedUncertain,     /* 3 圈数有歧义、突变或不符合模型 */
    speedLinkError      /* 4 串口、帧格式、校验或超时故障 */
} SpeedState;

extern volatile SpeedState speedState;
extern volatile bool speedValid;
extern volatile int speed;              /* RPM。无效时可能短暂保留估算，仅用于上位机显示 */
extern volatile uint32_t angleCount;    /* 最新有效角度计数，0..262143 对应一圈 */
extern volatile uint32_t sampleGapMs;   /* 相邻有效应答接收间隔，毫秒。第一帧为 0 */
extern volatile uint32_t encoderErrors; /* 通信错误累计次数，不含估算歧义 */

/* 调用顺序固定。无阻塞，故障通过 speedState 和 speedValid 返回。 */
void encoderInit(void);     /* USART1 初始化后调用一次 */
void encoderTick(void);     /* 每 1 ms 由 SysTick 调用，收帧、检查超时、安排查询 */
void encoderService(void);  /* 主循环每次调用，只有新数据到达时才计算轮速 */
#endif
