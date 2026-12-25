#ifndef PLAYER_H
#define PLAYER_H
#include <stdint.h>
#include <stdbool.h>
#include <string.h>

/* 所有时间均以毫秒计。四字节音符直接对应小端串口载荷。 */
typedef struct {
    uint8_t key, velocity;
    uint16_t ms;
} Note;

typedef struct {
    uint8_t volume, minutes;
} Config;

typedef char check_note_size[(sizeof(Note) == 4) ? 1 : -1];

enum { MAX_NOTES = 1272, FIFO = 128, REST = 255, MIN_KEY = 55, MAX_KEY = 96 };

/* 高增益版默认 20 档；半量程版以原高增益 25 档（新版 50 档）启动。 */
#if defined(PLAYER_HIGH_GAIN) && !defined(PLAYER_HIGH_GAIN_HALF)
enum { DEFAULT_VOLUME = 20 };
#else
enum { DEFAULT_VOLUME = 50 };
#endif

enum { IDLE, LOCAL, LIVE, PAUSED, WRITING, LOCKED };

enum { DRIVER = 1, LOW_VIN = 2, RESET_FAULT = 4, ADC_BAD = 8, CLOCK_BAD = 16 };

enum { OK, BAD_ARG, BUSY, LIMIT, BROKEN, FAULT, IO_FAIL, ORDER, VERSION };

typedef struct {
    const Note *song;
    Config cfg;
    uint32_t elapsed, last, contact, hash;
    uint16_t size, index, left, head, count, next;
    uint8_t state, resume, reason, custom;
    bool end;
    Note queue[FIFO], current;
} Player;

extern Player p;
extern volatile uint8_t trips;
extern uint16_t millivolts;

/* 将过短的导通时间量化为至少 24 tick 的脉冲，两个极性分别累计余量。
 * wave 为 0～256，gain 为不超过 limit × 256 的 Q8 增益。
 * 正负半周分别积累量化误差，返回不超过当前音源上限的比较寄存器值。 */
static inline unsigned pulse_width(unsigned wave, unsigned gain, volatile uint16_t *err, unsigned limit) {
    unsigned sum = *err + ((wave * gain + 128u) >> 8);
    unsigned width = sum >> 8;
    if (width < 24u)
        width = 0;
    if (width > limit)
        width = limit;
    *err = (uint16_t)(sum - (width << 8));
    return width;
}

uint32_t now_ms(void);
void silence(void);
void sound(Note n, uint8_t level);
void check_power(void);
void uart_write(const uint8_t *data, unsigned n);
int uart_read(void);
const uint8_t *flash_ptr(uint32_t addr);
bool erase_page(uint32_t addr);
bool flash_write(uint32_t addr, const void *src, unsigned bytes);

static inline uint16_t get16(const uint8_t *v) {
    return v[0] | ((uint16_t)v[1] << 8);
}

static inline uint32_t get32(const uint8_t *v) {
    return get16(v) | ((uint32_t)get16(v + 2) << 16);
}

static inline void put16(uint8_t *v, uint16_t n) {
    v[0] = (uint8_t)n;
    v[1] = (uint8_t)(n >> 8);
}

static inline void put32(uint8_t *v, uint32_t n) {
    put16(v, (uint16_t)n);
    put16(v + 2, (uint16_t)(n >> 16));
}

uint32_t crc32(const void *v, unsigned n);
uint16_t crc16(const uint8_t *v, unsigned n);
bool valid_notes(const uint8_t *v, unsigned count);
void load_saved(void);
int begin_upload(uint16_t count, uint32_t hash);
int upload(uint16_t offset, const uint8_t *data, unsigned n);
int commit(void);
int save_cfg(void);
void start_player(void);
void halt(uint8_t reason);
void advance(void);
int command(uint8_t op, const uint8_t *v, unsigned n);
void receive(uint8_t b);
void poll_uart(void);
#endif
