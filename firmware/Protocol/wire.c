#include "player.h"

/* 同步字后面是版本、操作、序号、长度。CRC 不含同步字和校验字段本身。 */
uint16_t crc16(const uint8_t *v, unsigned n) {
    uint16_t c = 0xffff;
    while (n--) {
        c ^= (uint16_t)*v++ << 8;
        for (int i = 0; i < 8; i++)
            c = (uint16_t)((c << 1) ^ ((c & 0x8000) ? 0x1021 : 0));
    }
    return c;
}

static uint8_t buf[266], reply[34], last_request[266];
static unsigned pos, prev;
static uint32_t tick, answered;

static void handle(void) {
    uint8_t op = buf[3];
    uint32_t now = now_ms();
    /* 一发一答。缓存完整请求，避免短时重试重复擦写或追加音符。 */
    bool duplicate = op != 1 && prev == pos && now - answered < 2000 && !memcmp(last_request, buf, pos);
    /* 重试只复用操作结果，故障、剩余容量和计时需要按当前状态重新上报。 */
    int result = duplicate ? reply[8] : (buf[2] == 1 ? command(op, buf + 8, pos - 10) : VERSION);
    advance();
    memcpy(last_request, buf, pos);
    prev = pos;
    if (!duplicate)
        answered = now_ms();
    memcpy(reply, buf, 6);
    reply[2] = 1;
    reply[3] = op | 0x80;
    put16(reply + 6, 24);
    uint8_t *v = reply + 8;
    v[0] = (uint8_t)result;
    v[1] = p.state;
    v[2] = p.cfg.volume;
    v[3] = p.cfg.minutes;
    v[4] = trips;
    v[5] = p.reason;
    v[6] = p.custom;
    v[7] = (uint8_t)(FIFO - p.count);
    put16(v + 8, millivolts);
    put16(v + 10, p.size);
    put16(v + 12, p.index);
    put16(v + 14, MAX_NOTES);
    put32(v + 16, p.elapsed);
    put32(v + 20, p.hash);
    put16(v + 24, crc16(reply + 2, 30));
    uart_write(reply, sizeof reply);
}

void receive(uint8_t b) {
    uint32_t now = now_ms();
    if (now - tick > 80)
        pos = 0;
    tick = now;
    if (!pos && b != 0xa5)
        return;
    if (pos == 1 && b != 0x5a) {
        pos = (b == 0xa5);
        return;
    }
    buf[pos++] = b;
    if (pos < 8)
        return;
    unsigned len = get16(buf + 6);
    if (len > 256) {
        pos = 0;
        return;
    }
    if (pos == len + 10) {
        if (crc16(buf + 2, pos - 4) == get16(buf + pos - 2))
            handle();
        pos = 0;
    }
}

/* 每轮限制解析字节数，防止持续噪声挤占播放调度。 */
void poll_uart(void) {
    for (int i = 0; i < 64; i++) {
        int v = uart_read();
        if (v < 0)
            break;
        receive((uint8_t)v);
    }
}
