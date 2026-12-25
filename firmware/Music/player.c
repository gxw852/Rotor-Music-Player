#include "player.h"
Player p;
/* 仅把内置生日歌升高一个八度（D5～D6），让音域靠近实机试响的 1 kHz。
 * 力度用满 127，仍受实时音量控制。休止、节拍、用户曲与串口音高不变。 */
#define N(k, d) {(k) + 12, 127, d}
#define BREATH {REST, 0, 120}
static const Note birthday[] = {N(62, 375), N(62, 125), N(64, 500), N(62, 500),  N(67, 500),    N(66, 880),
                                BREATH,     N(62, 375), N(62, 125), N(64, 500),  N(62, 500),    N(69, 500),
                                N(67, 880), BREATH,     N(62, 375), N(62, 125),  N(74, 500),    N(71, 500),
                                N(67, 500), N(66, 500), N(64, 880), BREATH,      N(72, 375),    N(72, 125),
                                N(71, 500), N(67, 500), N(69, 500), N(67, 1400), {REST, 0, 800}};

bool valid_notes(const uint8_t *v, unsigned count) {
    for (; count; count--, v += 4)
        if (!get16(v + 2) || v[1] > 127 || (v[0] != REST && (v[0] < MIN_KEY || v[0] > MAX_KEY)))
            return false;
    return true;
}

/* 停机不恢复之前的音源。故障优先，串口 STOP 不能清除锁定。 */
void halt(uint8_t reason) {
    silence();
    p.state = trips ? LOCKED : IDLE;
    p.reason = reason;
    p.count = p.left = p.head = 0;
    p.end = false;
}

static void play(uint8_t mode) {
    if (p.state != LOCAL && p.state != LIVE && p.state != PAUSED)
        p.elapsed = 0;
    halt(0);
    if (trips)
        return;
    p.state = mode;
    p.index = p.next = 0;
    p.contact = p.last = now_ms();
}

void start_player(void) {
    memset(&p, 0, sizeof p);
    p.song = birthday;
    p.size = sizeof birthday / sizeof(Note);
    p.cfg.volume = DEFAULT_VOLUME;
    p.cfg.minutes = 10;
#ifndef PLAYER_BIRTHDAY_TRIAL
    load_saved();
#endif
#ifdef PLAYER_ENHANCED_TRIAL
    /* 增强版先用于分档实测。每次上电待机，并限制初始音量与时间，避免旧配置自动高档播放。 */
    if (p.cfg.volume > 25u)
        p.cfg.volume = 25u;
    p.cfg.minutes = 1;
    halt(0);
#else
    /* 正式版读取保存曲目和配置后从头循环，恢复播放器原有的脱机工作方式。 */
    play(LOCAL);
#endif
}

/* 使用无符号差值处理 tick 回绕。切换、循环和长休止都不重置定时器。 */
void advance(void) {
    uint32_t now = now_ms(), dt = now - p.last;
    p.last = now;
    if (trips) {
        if (p.state != LOCKED)
            halt(5);
        return;
    }
    if (p.state == WRITING && now - p.contact >= 3000) {
        halt(2);
        return;
    }
    if ((p.state == LIVE || (p.state == PAUSED && p.resume == LIVE)) && now - p.contact >= 350) {
        halt(2);
        return;
    }
    if (p.state != LOCAL && p.state != LIVE)
        return;
    p.elapsed += dt;
    if (p.elapsed >= 60000u * p.cfg.minutes) {
        halt(1);
        return;
    }
    while (dt >= p.left) {
        dt -= p.left;
        if (p.state == LOCAL) {
#ifdef PLAYER_BIRTHDAY_TRIAL
            /* 末尾休止也计入一次播放，下一次取音前关断并留在待机。 */
            if (p.index >= p.size) {
                halt(4);
                return;
            }
#endif
            p.current = p.song[p.index++];
#ifndef PLAYER_BIRTHDAY_TRIAL
            if (p.index >= p.size)
                p.index = 0;
#endif
        } else {
            if (!p.count) {
                if (p.next || p.end)
                    halt(p.end ? 4 : 3);
                return;
            }
            p.current = p.queue[p.head++ % FIFO];
            p.count--;
        }
        p.left = p.current.ms;
        if (!p.left) {
            halt(3);
            return;
        }
        if (dt < p.left) {
            Note n = p.current;
            n.ms -= (uint16_t)dt;
            sound(n, p.cfg.volume);
        }
    }
    p.left -= (uint16_t)dt;
}

/* 每个操作先验证状态和长度，再修改共享播放状态。 */
int command(uint8_t op, const uint8_t *v, unsigned n) {
    bool stream = p.state == LIVE || (p.state == PAUSED && p.resume == LIVE);
    if (op == 1 || op == 2)
        return n ? BAD_ARG : OK;
    if (op == 0x13 && !n) {
        halt(0);
        return OK;
    }
    if (trips)
        return FAULT;
#ifdef PLAYER_BIRTHDAY_TRIAL
    /* 只允许查询、停止和调低至 0～50。串口不能重播、换曲或保存设置。 */
    if (op != 0x14)
        return BUSY;
    if (n != 1 || *v > 50)
        return BAD_ARG;
#endif
    if (p.state == WRITING && (op < 0x31 || op > 0x33))
        return BUSY;
    switch (op) {
    case 0x10:
        if (n)
            return BAD_ARG;
        play(LOCAL);
        break;
    case 0x11:
        if (n || !(p.state == LOCAL || p.state == LIVE))
            return BUSY;
        p.resume = p.state;
        p.state = PAUSED;
        silence();
        break;
    case 0x12:
        if (n || p.state != PAUSED)
            return BUSY;
        p.state = p.resume;
        p.last = now_ms();
        if (p.left) {
            Note note = p.current;
            note.ms = p.left;
            sound(note, p.cfg.volume);
        }
        break;
    case 0x14:
        if (n != 1 || *v > 100)
            return BAD_ARG;
        p.cfg.volume = *v;
        if ((p.state == LOCAL || p.state == LIVE) && p.left) {
            Note note = p.current;
            note.ms = p.left;
            sound(note, *v);
        }
        break;
    case 0x15:
        if (n != 1 || !*v || *v > 10)
            return BAD_ARG;
        p.cfg.minutes = *v;
        if ((p.state == LOCAL || p.state == LIVE || p.state == PAUSED) && p.elapsed >= 60000u * (*v))
            halt(1);
        break;
    case 0x16:
        /* 兼容无载荷的旧上位机。新上位机把用户点击保存时的两个值一起发送，
         * 以免拖动滑块与串口线程交错时，实际写入的是上一次音量。 */
        if (n && (n != 2 || v[0] > 100 || !v[1] || v[1] > 10))
            return BAD_ARG;
        halt(0);
        if (n == 2) {
            p.cfg.volume = v[0];
            p.cfg.minutes = v[1];
        }
        return save_cfg();
    case 0x20:
        if (n)
            return BAD_ARG;
        play(LIVE);
        break;
    case 0x21:
        if (!stream || p.end)
            return BUSY;
        if (n < 6 || (n - 2) % 4 || !valid_notes(v + 2, (n - 2) / 4))
            return BAD_ARG;
        if (get16(v) != p.next)
            return ORDER;
        if ((n - 2) / 4 + p.count > FIFO)
            return LIMIT;
        for (unsigned i = 2; i < n; i += 4) {
            memcpy(&p.queue[(p.head + p.count) % FIFO], v + i, 4);
            p.count++;
            p.next++;
        }
        p.contact = now_ms();
        break;
    case 0x22:
        if (!stream || n)
            return BUSY;
        p.end = true;
        p.contact = now_ms();
        break;
    case 0x23:
        /* 播放刚好结束时也返回状态，避免最后一帧心跳把正常结束误报为忙。 */
        if (n)
            return BAD_ARG;
        if (stream)
            p.contact = now_ms();
        break;
    case 0x30:
        if (n != 6 || !get16(v) || get16(v) > MAX_NOTES)
            return LIMIT;
        halt(0);
        if (begin_upload(get16(v), get32(v + 2)) != OK)
            return IO_FAIL;
        p.state = WRITING;
        p.contact = now_ms();
        break;
    case 0x31:
        if (p.state != WRITING || n < 6 || (n - 2) % 4)
            return BAD_ARG;
        p.contact = now_ms();
        return upload(get16(v), v + 2, n - 2);
    case 0x32:
        if (p.state != WRITING || n)
            return BUSY;
        halt(0);
        return commit();
    case 0x33:
        if (p.state != WRITING || n)
            return BUSY;
        halt(0);
        break;
    default:
        return BAD_ARG;
    }
    return OK;
}
