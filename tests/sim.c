#include "player.h"
#include <stdio.h>
#include <assert.h>
#include <fcntl.h>
#include <io.h>
/* 将真实的播放器、存储和串口解析器链接到模拟板，替代寄存器与物理 Flash。 */
static uint8_t mem[12288], backup[12288], ans[34];
static uint32_t clock_ms;
static int budget = -1, active, received;
volatile uint8_t trips;
uint16_t millivolts = 3940;

uint32_t now_ms(void) {
    return clock_ms;
}

void silence(void) {
    active = 0;
}

void sound(Note n, uint8_t v) {
    active = n.key != REST && n.velocity && v;
}

void check_power(void) {}

void uart_write(const uint8_t *d, unsigned n) {
    assert(n == 34);
    memcpy(ans, d, n);
    received++;
}

int uart_read(void) {
    return -1;
}

static uint8_t *ptr(uint32_t a) {
    assert(a >= 0x08005000 && a < 0x08008000);
    return mem + (a - 0x08005000);
}

const uint8_t *flash_ptr(uint32_t a) {
    return ptr(a);
}

bool erase_page(uint32_t a) {
    assert(!active && !(a % 1024));
    if (!budget)
        return false;
    budget--;
    memset(ptr(a), 255, 1024);
    return true;
}

bool flash_write(uint32_t a, const void *src, unsigned n) {
    assert(!active && !(a % 2) && !(n % 2));
    for (unsigned i = 0; i < n; i += 2) {
        if (!budget)
            return false;
        budget--;
        assert(get16(ptr(a + i)) == 65535);
        memcpy(ptr(a + i), (const uint8_t *)src + i, 2);
    }
    return true;
}

static void tick(unsigned d) {
    clock_ms += d;
    advance();
}

static int write_song(uint8_t *data, unsigned n) {
    uint8_t b[6];
    put16(b, n / 4);
    put32(b + 2, crc32(data, n));
    if (command(48, b, 6))
        return -1;
    for (unsigned i = 0; i < n; i += 252) {
        unsigned size = n - i > 252 ? 252 : n - i;
        uint8_t buf[254];
        put16(buf, i);
        memcpy(buf + 2, data + i, size);
        if (command(49, buf, size + 2))
            return -1;
    }
    return command(50, 0, 0);
}

static void reset(void) {
    silence();
    trips = 0;
    budget = -1;
    start_player();
    advance();
}

#ifdef PLAYER_HIGH_GAIN
/* 旧配置只含两字节，升级时按新刻度读取；新版保存带刻度标记，重启不会反复缩小音量。 */
static void test_config_migration(void) {
    uint8_t *h = ptr(0x08007800);
    memset(h, 0, 32);
    h[32] = 100;
    h[33] = 7;
    put32(h, 0x314d424cu);
    put32(h + 4, 1);
    put16(h + 8, 2);
    put32(h + 12, crc32(h + 32, 2));
    put32(h + 16, crc32(h, 16));
    put16(h + 30, 0x51a7);
    reset();
    assert(p.cfg.volume == DEFAULT_VOLUME && p.cfg.minutes == 7);
#ifdef PLAYER_HIGH_GAIN_HALF
    /* 模拟上一版高增益设置已保存为 80；升级后新刻度首次启动恢复默认 50。 */
    h = ptr(0x08007c00);
    memset(h, 0, 32);
    h[32] = 80;
    h[33] = 6;
    put16(h + 34, 0x4847);
    put32(h, 0x314d424cu);
    put32(h + 4, 2);
    put16(h + 8, 4);
    put32(h + 12, crc32(h + 32, 4));
    put32(h + 16, crc32(h, 16));
    put16(h + 30, 0x51a7);
    reset();
    assert(p.cfg.volume == 50 && p.cfg.minutes == 6);
#endif
    uint8_t pair[] = {37, 5};
    assert(command(22, pair, 2) == OK);
    reset();
    assert(p.cfg.volume == 37 && p.cfg.minutes == 5);
#ifdef PLAYER_HIGH_GAIN_HALF
    assert(get16(ptr(0x08007800) + 8) == 4 && get16(ptr(0x08007800) + 34) == 0x4848);
#else
    assert(get16(ptr(0x08007c00) + 8) == 4);
#endif
    memset(mem, 255, sizeof mem);
    reset();
    assert(p.cfg.volume == DEFAULT_VOLUME && p.cfg.minutes == 10);
    printf("PASS high gain configuration: legacy starts at %u, saved new 37 restores as 37\n", DEFAULT_VOLUME);
}
#endif

static void test(void) {
#ifdef PLAYER_HIGH_GAIN
    test_config_migration();
#endif
    /* 低音量不产生超窄脉冲；累积输出的面积误差应小于一个最小脉冲。 */
    for (unsigned gain = 1; gain <= 48 * 256; gain += 13) {
        uint16_t err = 0;
        unsigned sum = 0;
        for (unsigned k = 0; k < 512; k++) {
            unsigned w = pulse_width(255, gain, &err, 48);
            assert(w == 0 || (w >= 24 && w <= 48));
            sum += w;
        }
        assert(err < 24 * 256 && sum * 256 + err == 512 * ((255 * gain + 128) >> 8));
    }
    puts("PASS modulation: pulse floor, maximum and accumulated area");
    assert(crc16((uint8_t *)"123456789", 9) == 0x29b1 && crc32("123456789", 9) == 0xcbf43926);
    clock_ms = 0xffffff00;
    reset();
    assert(active && p.cfg.volume == DEFAULT_VOLUME && p.cfg.minutes == 10);
    assert(!p.custom && p.current.key == 74 && p.current.velocity == 127);
    for (int i = 0; i < 599999; i++)
        tick(1);
    assert(p.state == LOCAL);
    tick(1);
    assert(p.state == IDLE && !active && p.reason == 1);
    reset();
    tick(20);
    assert(!command(17, 0, 0));
    tick(60000);
    assert(!active && p.elapsed == 20);
    assert(!command(18, 0, 0));
    tick(10);
    assert(active && p.elapsed == 30);
    uint8_t tune[] = {60, 100, 244, 1, 255, 0, 100, 0, 63, 90, 100, 0};
    assert(!write_song(tune, 12));
    reset();
    assert(p.custom && p.size == 3 && p.current.key == 60);
    tick(500);
    assert(!active);
    tick(100);
    assert(active);
    tick(100);
    assert(p.current.key == 60);
    memcpy(backup, mem, sizeof mem);
    tune[0] = 70;
    for (int i = 0; i < 22; i++) {
        memcpy(mem, backup, sizeof mem);
        reset();
        budget = i;
        assert(write_song(tune, 12) != 0);
        reset();
        assert(p.current.key == 60);
    }
    assert(!write_song(tune, 12));
    reset();
    assert(p.current.key == 70);
    mem[5120 + 32] ^= 1;
    reset();
    assert(p.current.key == 60);
    uint8_t big[5088];
    for (int i = 0; i < 5088; i += 4)
        memcpy(big + i, tune, 4);
    assert(!write_song(big, 5088));
    reset();
    assert(p.size == 1272);
    uint8_t oversized[] = {249, 4, 0, 0, 0, 0};
    assert(command(48, oversized, 6) == LIMIT && p.state == LOCAL);
    uint8_t x = 4;
    assert(!command(21, &x, 1));
    x = 32;
    assert(!command(20, &x, 1));
    assert(!command(22, 0, 0));
    reset();
    assert(p.cfg.volume == 32 && p.cfg.minutes == 4);
    const int config_interruptions =
#ifdef PLAYER_HIGH_GAIN
        14;
#else
        13;
#endif
    for (int i = 0; i < config_interruptions; i++) {
        p.cfg.volume = 90;
        budget = i;
        assert(command(22, 0, 0) != OK);
        reset();
        assert(p.cfg.volume == 32);
    }
    p.cfg.volume = 9;
    assert(write_song(tune, 12) == OK && p.cfg.volume == 9);
    reset();
    assert(p.cfg.volume == 32);
    uint8_t slice[] = {0, 0, 69, 80, 232, 3};
    assert(!command(32, 0, 0));
    assert(!command(33, slice, 6));
    tick(0);
    tick(349);
    assert(active);
    tick(1);
    assert(!active && p.state == IDLE && !p.count);
    reset();
    trips = DRIVER;
    tick(1);
    assert(!active && p.state == LOCKED && command(16, 0, 0) == FAULT);
    trips = 0;
    reset();
    uint8_t junk[] = {165, 90, 1, 19, 0, 0, 0, 0, 0, 0};
    for (unsigned i = 0; i < sizeof junk; i++)
        receive(junk[i]);
    assert(!received && p.state == LOCAL);
    /* 重传相同请求不能把故障之前的播放状态重新发给电脑。 */
    uint8_t status[] = {165, 90, 1, 2, 1, 0, 0, 0, 0, 0};
    put16(status + 8, crc16(status + 2, 6));
    for (unsigned i = 0; i < sizeof status; i++)
        receive(status[i]);
    assert(received == 1 && ans[9] == LOCAL);
    trips = DRIVER;
    for (unsigned i = 0; i < sizeof status; i++)
        receive(status[i]);
    assert(received == 2 && ans[9] == LOCKED && ans[12] == DRIVER && !active);
    reset();
    uint8_t old_key = p.song[0].key;
    uint8_t header[] = {1, 0, 0, 0, 0, 0}, chunk[] = {0, 0, 60, 80, 100, 0};
    assert(command(48, header, 6) == OK && !active);
    assert(command(49, chunk, 6) == OK && command(50, 0, 0) == BROKEN);
    reset();
    assert(p.song[0].key == old_key);
    assert(command(48, header, 6) == OK);
    tick(3001);
    assert(p.state == IDLE && !active && command(49, chunk, 6) != OK);
    reset();
    uint8_t pair[] = {101, 5};
    assert(command(22, pair, 2) == BAD_ARG && p.state == LOCAL);
    pair[0] = 8;
    assert(command(22, pair, 2) == OK);
    reset();
    assert(p.cfg.volume == 8 && p.cfg.minutes == 5);
    tick(61000);
    x = 1;
    assert(command(21, &x, 1) == OK && p.state == IDLE && !active);
    assert(!command(32, 0, 0));
    assert(!command(33, slice, 6));
    tick(0);
    for (int i = 0; i < 10; i++) {
        assert(!command(35, 0, 0));
        tick(100);
    }
    assert(p.state == IDLE && p.reason == 3 && !active);
    puts("PASS status retry after fault, CRC rejection, upload timeout, settings, shortened timer, "
         "underrun");
    printf("PASS firmware: CRC, wrap, 600s, pause, rest, fault, 22 song + %d config interruptions, corrupt "
           "slot, 1272 records, timeout, invalid frame\n", config_interruptions);
}

int main(int argc, char **argv) {
    (void)argv;
    memset(mem, 255, sizeof mem);
    reset();
    if (argc == 1) {
        test();
        return 0;
    }
    /* 二进制管道的模拟时钟：先传 4 字节时间增量，再传 2 字节长度与原始串口包。 */
    _setmode(_fileno(stdin), _O_BINARY);
    _setmode(_fileno(stdout), _O_BINARY);
    uint8_t hdr[6];
    while (fread(hdr, 1, 6, stdin) == 6) {
        if (get32(hdr) == 0xffffffff)
            reset();
        else
            tick(get32(hdr));
        received = 0;
        for (int i = 0; i < get16(hdr + 4); i++)
            receive((uint8_t)getchar());
        if (received == 1)
            fwrite(ans, 1, 34, stdout);
        else {
            uint8_t empty[34] = {0};
            fwrite(empty, 1, 34, stdout);
        }
        fflush(stdout);
    }
    return 0;
}
