#include "main.h"
#include "encoder.h"

extern UART_HandleTypeDef huart1;
volatile int speed;
volatile bool speedValid;
volatile SpeedState speedState;
volatile uint32_t sampleGapMs, angleCount, encoderErrors;

#define countsPerTurn 262144
#define replySize 9
#define bufferSize 32
#define angleTolerance (countsPerTurn * 10 / 360)  /* 匀速拟合最大误差 10° */
#define maxStep (countsPerTurn * 9 / 10)           /* 模型限于每 10 ms 不超过 0.9 圈 */

static uint8_t query[8] = {encoderId, 3, 0, 0xD5, 0, 2, 0, 0};
static uint8_t receivedByte;
static volatile uint8_t bytes[bufferSize];
static volatile uint8_t writeIndex, readIndex;
static volatile bool receiveError;
static uint8_t reply[replySize];
static int replyLength;
static bool waitingForReply;
static volatile bool initialized;
static uint32_t lastSampleMs, lastQueryMs, lastByteMs;
static uint8_t queryPhase;

/* 中断保存原始数据，主循环只处理副本。版本号防止计算期间通信故障被旧结果覆盖。 */
typedef struct {
    uint32_t angle[4];
    uint32_t gap[3];
} AngleWindow;

static volatile AngleWindow window;
static volatile unsigned frameCount, version;

/* Modbus RTU 校验。发送时先放低字节，再放高字节。 */
uint16_t modbusCrc(const uint8_t *data, int length)
{
    uint16_t crc = 0xFFFF;
    for (int i = 0; i < length; i++) {
        crc ^= data[i];
        for (int bit = 0; bit < 8; bit++) {
            crc = (crc & 1) ? ((crc >> 1) ^ 0xA001) : (crc >> 1);
        }
    }
    return crc;
}

/* 手册第 15 页：地址、03、04、四个角度字节、两个校验字节。 */
bool decodeAngle(const uint8_t *frame, uint32_t *counts)
{
    uint16_t crc = modbusCrc(frame, 7);
    if (frame[0] != encoderId || frame[1] != 3 || frame[2] != 4 ||
        frame[7] != (uint8_t)crc || frame[8] != (crc >> 8)) {
        return false;
    }
    uint32_t value = ((uint32_t)frame[3] << 24) | ((uint32_t)frame[4] << 16) |
                     ((uint32_t)frame[5] << 8) | frame[6];
    if (value >= countsPerTurn) return false;
    *counts = value;
    return true;
}

static int magnitude(int value)
{
    return value < 0 ? -value : value;
}

/* 去掉整圈，保留有方向的半圈以内余量。此时还不能直接换算为转速。 */
static int wrapCount(int delta)
{
    int offset = (int)((uint32_t)(delta + countsPerTurn / 2) % countsPerTurn);
    return offset - countsPerTurn / 2;
}

static int wheelRpm(int step)
{
    /* step 是编码器每 10 ms 的计数。换算到车轮时乘 30/68。 */
    uint64_t top = (uint64_t)step * 6000 * encoderTeeth;
    uint32_t bottom = countsPerTurn * wheelTeeth;
    return (int)((top + bottom / 2) / bottom);
}

typedef struct {
    int step;       /* 编码器每 10 ms 的计数 */
    int error;      /* 三段角度中的最大残差，单位为计数 */
    bool changing;
    int ticks[3];    /* 每段对应几个 10 ms 的内部更新时间 */
    int distance[3]; /* 补圈后的实际候选位移，相邻窗口应共享两段 */
} Estimate;

/* 尝试一种取样时长与整圈数组合。首段确定大致速度，另两段补最接近的整圈。
 * 相邻段若相差太大，不用上次速度强行补圈。整数运算，只有最后换算 rpm 用 64 位。 */
static bool fitMotion(const int delta[3], const int ticks[3], int turns, Estimate *fit)
{
    int *distance = fit->distance;
    int rate[3];
    int first = (delta[0] + turns * countsPerTurn) / ticks[0];
    if (first < -angleTolerance || first > maxStep) return false;

    int sum = 0, weight = 0;
    for (int i = 0; i < 3; i++) {
        fit->ticks[i] = ticks[i];
        int expected = first * ticks[i];
        distance[i] = expected + wrapCount(delta[i] - expected);
        rate[i] = distance[i] / ticks[i];
        if (rate[i] < -angleTolerance || rate[i] > maxStep) return false;
        sum += distance[i] * ticks[i];
        weight += ticks[i] * ticks[i];
    }

    /* 拟合一个共同的速度，检查它能否解释每段的实测角度。 */
    int average = sum / weight;
    int worst = 0;
    for (int i = 0; i < 3; i++) {
        int error = magnitude(distance[i] - average * ticks[i]);
        if (error > worst) worst = error;
    }
    if (worst <= angleTolerance) {
        fit->step = average;
        fit->error = worst;
        fit->changing = false;
        return true;
    }

    /* 缓慢加减速时，三段的速度应有相同变化趋势。
     * 用首末两段中点的速率插值预测中段，最多允许 6° 误差。
     * 首末速率相差超过 0.125 圈/10 ms 时拒绝外推，等下一个四帧窗口。 */
    int change = rate[2] - rate[0];
    if (magnitude(change) > countsPerTurn / 8) return false;
    if (change >= 0 && (rate[1] < rate[0] || rate[1] > rate[2])) return false;
    if (change < 0 && (rate[1] > rate[0] || rate[1] < rate[2])) return false;
    int left = ticks[0] + ticks[1];
    int span = left + ticks[1] + ticks[2];
    int middle = rate[0] + change * left / span;
    int error = magnitude(distance[1] - middle * ticks[1]);
    if (error > countsPerTurn * 6 / 360) return false;
    fit->step = rate[2];  /* 最近一段的速度，不再平滑 */
    fit->error = error;
    fit->changing = true;
    return true;
}

/* 25 ms 查询可能跨 2 或 3 次内部更新。每三次插入一次 30 ms 查询，
 * 给模型一个约 3 步的时间参照。只比较符合本次实际接收间隔的组合。
 * 同时存在不同的合理速度时拒绝显示，不选择最接近上次速度的解。 */
static bool estimateSpeed(const AngleWindow *samples, const Estimate *past, Estimate *best)
{
    int delta[3];
    for (int i = 0; i < 3; i++) {
        int movement = (int)samples->angle[i + 1] - (int)samples->angle[i];
        delta[i] = wrapCount(encoderDirection * movement);
    }
    bool ambiguous = false;
    best->error = countsPerTurn;
#if queryIntervalMs == 25
    /* 25 + 25 + 30 = 80 ms。正常交错时只接受合计 8 步的组合。
     * 排除将同一段匀速运动误解为 7 步的另一种转速。 */
    bool staggered = samples->gap[0] + samples->gap[1] + samples->gap[2] >= 78;
    /* 三位分别表示三段时间。全是 20 或全是 30 ms 无法区分整圈数。 */
    for (int pattern = 1; pattern < 7; pattern++) {
        int ticks[3];
        bool possible = true;
        for (int i = 0; i < 3; i++) {
            ticks[i] = 2 + ((pattern >> i) & 1);
            if (samples->gap[i] >= 28 && ticks[i] != 3) possible = false;
        }
        /* 传感器时钟与查询时钟有偏差。仅在已有稳定历史时允许
         * 80 ms 跨越 7 个内部周期，后面仍须验证两段重叠数据。 */
        bool shifted = staggered && ticks[0] + ticks[1] + ticks[2] != 8;
        if (!possible || (shifted && (!past || past->changing || past->step <= angleTolerance))) continue;
#else
    {
        const int ticks[3] = {1, 1, 1};
#endif
        for (int turns = 0; turns <= ticks[0]; turns++) {
            Estimate candidate;
            if (!fitMotion(delta, ticks, turns, &candidate)) continue;
#if queryIntervalMs == 25
            if (shifted && (candidate.changing ||
                magnitude(candidate.step - past->step) > angleTolerance / 4)) continue;
#endif
            /* ABCD → BCDE，BC 和 CD 是相同的原始数据，不可重新多算一圈。
             * 约束的只是重叠段，允许新一段因外力而减速。 */
            if (past && (candidate.distance[0] != past->distance[1] ||
                         candidate.distance[1] != past->distance[2])) continue;
            if (past && past->step > angleTolerance &&
                (ticks[0] != past->ticks[1] || ticks[1] != past->ticks[2])) continue;
            if (best->error != countsPerTurn) {
                for (int j = 0; j < 3; j++) {
                    if (best->distance[j] != candidate.distance[j]) ambiguous = true;
                }
            }
            if (candidate.error < best->error) *best = candidate;
        }
    }
    if (best->error == countsPerTurn || ambiguous)
        return false;
    /* 容忍零点附近微小的量化误差。此模型只估算指定方向。 */
    if (best->step < -countsPerTurn / 3600) return false;
    if (best->step < 0) best->step = 0;
    return true;
}

static void invalidate(SpeedState reason)
{
    speedValid = false;
    speed = 0;
    speedState = reason;
}

void encoderService(void)
{
    static unsigned processed;
    static int filtered;
    static Estimate previous;
    static unsigned matches;
    static uint32_t lastGoodMs;
    if (processed == version) return;

    /* 只在复制、发布时短暂屏蔽中断，计算过程允许 SysTick 和串口中断。 */
    uint32_t mask = __get_PRIMASK();
    __disable_irq();
    unsigned current = version;
    unsigned count = frameCount;
    AngleWindow samples = window;
    __set_PRIMASK(mask);

    if (current - processed != 1 || count < 4) matches = 0;
    processed = current;
    if (count < 4) return;

    Estimate fit;
    bool reliable = estimateSpeed(&samples, matches ? &previous : 0, &fit);
    int raw = reliable ? wheelRpm(fit.step) : 0;
    /* 重获信号或大跳变时用三个重叠窗口确认，避免一次急减速造成整圈误判。
     * 静止需要四帧都接近同一位置，不能只凭最后一段的角度不变就报零。 */
    bool stopped = reliable && raw == 0;
    if (stopped) {
        for (int i = 0; i < 3; i++) {
            if (magnitude(fit.distance[i]) > countsPerTurn / 1000) reliable = false;
        }
    }
    if (reliable && matches) {
        /* 低速时也检查相对跳变，避免某段取样时长从 30 误判为 20 ms。 */
        int jump = magnitude(fit.step - previous.step);
        if (jump > countsPerTurn / 12 ||
            (!previous.changing && jump > countsPerTurn / 90 && jump > previous.step / 3))
            matches = 0;
    }
    bool needsCheck = !stopped && matches < 2;
    bool smooth = reliable && !needsCheck && speedValid && !fit.changing &&
                  raw != 0 && magnitude(raw - speed) <= 20;
    int next = raw * filterStrength;
    if (smooth) next = filtered + raw - speed;

    mask = __get_PRIMASK();
    __disable_irq();
    if (current != version) {
        matches = 0;  /* 计算时来了新帧，不能再沿用旧窗口的重叠关系 */
    } else if (!reliable || needsCheck) {
        /* 仅供上位机显示。有效位始终为假，通信故障、静止或超时立即清除。 */
        int held = speed;
        if (!reliable) matches = 0;
        else {
            matches++;
            previous = fit;
        }
        invalidate(reliable ? speedCollecting : speedUncertain);
        if (held > 0 && lastSampleMs - lastGoodMs <= 90 &&
            magnitude(wrapCount((int)samples.angle[3] - (int)samples.angle[2])) > countsPerTurn / 1000)
            speed = held;
    } else {
        if (matches < 2) matches++;
        previous = fit;
        filtered = next;
        lastGoodMs = lastSampleMs;
        speed = (filtered + filterStrength / 2) / filterStrength;
        speedState = fit.changing ? speedChanging : speedSteady;
        speedValid = true;
    }
    __set_PRIMASK(mask);
}

static void loseSample(void)
{
    invalidate(speedLinkError);
    frameCount = 0;
    replyLength = 0;
    waitingForReply = false;
    encoderErrors++;
    version++;
}

static void recordAngle(uint32_t angle, uint32_t now)
{
    uint32_t gap = now - lastSampleMs;
    if (frameCount && (gap < queryIntervalMs - 2 || gap > maxSampleGapMs))
        loseSample();
    sampleGapMs = frameCount ? gap : 0;
    angleCount = angle;
    lastSampleMs = now;
    window.angle[0] = window.angle[1];
    window.angle[1] = window.angle[2];
    window.angle[2] = window.angle[3];
    window.angle[3] = angle;
    window.gap[0] = window.gap[1];
    window.gap[1] = window.gap[2];
    window.gap[2] = sampleGapMs;
    if (frameCount < 4) frameCount++;
    if (frameCount < 4) invalidate(speedCollecting);
    version++;
}

/* 串口中断只收字节，不在这里画屏幕、等待应答或做除法。 */
#ifdef ENCODER_PUSH_TEST
/* 保留启动后的串口原始字节，帧格式未知时也可通过 SWD 核对。 */
volatile uint8_t pushCapture[96];
volatile uint32_t pushBytes;
#endif
void HAL_UART_RxCpltCallback(UART_HandleTypeDef *port)
{
    if (port != &huart1) return;
#ifdef ENCODER_PUSH_TEST
    if (pushBytes < sizeof pushCapture) pushCapture[pushBytes] = receivedByte;
    if (pushBytes != UINT32_MAX) pushBytes++;
#endif
    uint8_t next = (writeIndex + 1) % bufferSize;
    if (next == readIndex) {
        receiveError = true;
    } else {
        bytes[writeIndex] = receivedByte;
        writeIndex = next;
    }
    if (HAL_UART_Receive_IT(port, &receivedByte, 1) != HAL_OK) receiveError = true;
}

void HAL_UART_ErrorCallback(UART_HandleTypeDef *port)
{
    if (port == &huart1) receiveError = true;
}

#if defined(ENCODER_SETUP) || defined(ENCODER_RESTORE)
#include "encoder_setup.inc"
#endif
void encoderInit(void)
{
#if defined(ENCODER_SETUP) || defined(ENCODER_RESTORE)
    encoderSetupStatus = configureEncoder();
    if (encoderSetupStatus != 100) {
        invalidate(speedLinkError);
        return;
    }
#endif
    uint16_t crc = modbusCrc(query, 6);
    query[6] = (uint8_t)crc;
    query[7] = (uint8_t)(crc >> 8);
    queryPhase = 2;  /* 首次立即发出，随后各间隔依次为 25、25、30 ms */
    lastQueryMs = HAL_GetTick() - longIntervalMs;
    receiveError = HAL_UART_Receive_IT(&huart1, &receivedByte, 1) != HAL_OK;
    initialized = true;
}

static void readByte(uint8_t value, uint32_t now)
{
    uint32_t newAngle;
    if (!encoderPushMode && !waitingForReply) return;
    if (replyLength == 0 && value != encoderId) return;
    if ((replyLength == 1 && value != 3) || (replyLength == 2 && value != 4)) {
        loseSample();
        return;
    }
    reply[replyLength++] = value;
    if (replyLength < replySize) return;

    replyLength = 0;
    waitingForReply = false;
    if (!decodeAngle(reply, &newAngle)) {
        loseSample();
        return;
    }
    recordAngle(newAngle, now);
}

/* 由 SysTick 每毫秒调用。收发都不等待 OLED 或主循环。 */
void encoderTick(void)
{
    if (!initialized) return;
    uint32_t now = HAL_GetTick();
    if (receiveError) {
        receiveError = false;
        readIndex = writeIndex;
        loseSample();
        if (huart1.RxState == HAL_UART_STATE_READY) {
            receiveError = HAL_UART_Receive_IT(&huart1, &receivedByte, 1) != HAL_OK;
        }
        return;
    }
    if (replyLength && now - lastByteMs > 3) loseSample();
    while (readIndex != writeIndex) {
        uint8_t value = bytes[readIndex];
        readIndex = (readIndex + 1) % bufferSize;
        lastByteMs = now;
        readByte(value, now);
    }
    if (frameCount && now - lastSampleMs > maxSampleGapMs) loseSample();
    uint32_t interval = (queryPhase == 2) ? longIntervalMs : queryIntervalMs;
    if (encoderPushMode || now - lastQueryMs < interval) return;
    if (replyLength || now - lastByteMs < 4) return;
    if (waitingForReply) loseSample();
    lastQueryMs = now;
    waitingForReply = HAL_UART_Transmit_IT(&huart1, query, sizeof(query)) == HAL_OK;
    if (!waitingForReply) loseSample();
    else queryPhase = (queryPhase + 1) % 3;
}
