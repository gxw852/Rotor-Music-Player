/* 运行实际开机、乐谱调度和 TIM3 中断，Flash 读取使用全擦除的模拟数据区。 */
#define flash_ptr physical_flash_ptr
#include "board_mock.h"
#undef flash_ptr

static uint8_t data_flash[12288];
const uint8_t *flash_ptr(uint32_t address) {
    assert(address >= 0x08005000u && address < 0x08008000u);
    return data_flash + (address - 0x08005000u);
}

#ifndef PLAYER_BIRTHDAY_TRIAL
static void check_source(unsigned mode, bool custom) {
    p.state = mode;
    p.custom = custom;
    silence();
    sound((Note){74, 127, 375}, 100);
    assert(!flat_drive);
    for (unsigned i = 0; i < 12000; i++) {
        TIM3_IRQHandler();
        assert(!tim.CCR2 && tim.CCR3 <= 48 && tim.CCR1 <= 48);
    }
}
#endif

int main(void) {
    memset(data_flash, 255, sizeof data_flash);
    gpio.IDR = 2;
    check_ac_outputs();
    start_player();
    assert(p.state == LOCAL && !p.custom && p.cfg.volume == 50 && p.size == 29);
    assert(p.cfg.minutes == 10);
    unsigned duration = 0, notes = 0;
    for (unsigned i = 0; i < p.size; i++) {
        Note n = p.song[i];
        duration += n.ms;
        if (n.key == REST) continue;
        assert(n.key >= 74 && n.key <= 86 && n.velocity == 127);
        notes++;
    }
    assert(notes == 25 && duration == 13700);
    unsigned a = 0, c = 0, max = 0;
    /* 逐样本保存 A、C 比较值，用同一套模拟时钟比对已试播版本和完整版。 */
#ifdef PLAYER_BIRTHDAY_TRIAL
    FILE *trace = fopen("build/trial-ac.raw", "wb");
#else
    FILE *trace = fopen("build/player-ac.raw", "wb");
#endif
    assert(trace);
    /* 逐载波检查整首歌和第一处循环边界。 */
    for (unsigned t = 0; t <= duration; t++) {
        advance();
        bool rest = p.current.key == REST;
#ifdef PLAYER_BIRTHDAY_TRIAL
        if (t == duration) {
            assert(p.state == IDLE && p.reason == 4 && p.index == p.size && !peak);
            break;
        }
#endif
        if (t == 0 || t == duration) assert(p.index == 1 && p.current.key == 74);
        if (!rest) assert(flat_drive && gpio.BSRR == 0x20005000u);
        else assert(!peak && gpio.BRR == 0x7000u);
        for (unsigned i = 0; i < 32; i++) {
            TIM3_IRQHandler();
            assert(!tim.CCR2 && !(tim.CCR1 && tim.CCR3));
            unsigned w = tim.CCR3 + tim.CCR1;
            assert(!w || (!rest && w >= 24 && w <= 200));
            if (t < duration) {
                assert(fputc(tim.CCR3, trace) != EOF);
                assert(fputc(tim.CCR1, trace) != EOF);
            }
            if (w > max) max = w;
            if (t < 375) {
                a += tim.CCR3;
                c += tim.CCR1;
            }
        }
        SysTick_Handler();
    }
    assert(ftell(trace) == 2L * 32 * (long)duration);
    int closed = fclose(trace);
    assert(closed == 0);
    assert(max == 200 && a > 1000000 && c > 1000000);
    assert(labs((long)a - (long)c) * 100 < a + c);
    printf("PASS Birthday: %u notes, %u ms, max %u, first D5 A=%u C=%u\n", notes, duration, max, a, c);
#ifdef PLAYER_BIRTHDAY_TRIAL
    for (unsigned t = 0; t < 30000; t++) {
        SysTick_Handler();
        advance();
        TIM3_IRQHandler();
        assert(p.state == IDLE && !trips && !peak && gpio.BRR == EN && !tim.CCR1 && !tim.CCR2 && !tim.CCR3);
    }
    assert(command(0x10, NULL, 0) == BUSY && command(0x20, NULL, 0) == BUSY);
    ms = 0;
    start_player();
    advance();
    uint8_t volume = 51;
    assert(command(0x14, &volume, 1) == BAD_ARG && p.cfg.volume == 50 && peak == 200u * 256);
    ms = 13999;
    SysTick_Handler();
    advance();
    assert(p.state == LOCKED && trips == CLOCK_BAD && !peak && gpio.BRR == EN);
    trips = ms = 0;
    start_player();
    advance();
    EXTI1_IRQHandler();
    advance();
    assert(p.state == LOCKED && trips == DRIVER && gpio.BRR == EN && !peak);
    puts("PASS one-shot, idle, replay and gain limits, timeout and fault shutdown");
#else
    /* 接续第一轮，覆盖 600 s 内全部 1920 万个载波周期，检查跨曲循环和中途停机。 */
    unsigned loops = 1;
    for (unsigned t = duration + 1; t < 600000u; t++) {
        advance();
        assert(p.state == LOCAL && p.elapsed == t && !trips);
        if (t % duration == 0) {
            assert(p.index == 1 && p.current.key == 74 && p.left == 375);
            loops++;
        }
        for (unsigned i = 0; i < 32; i++) {
            TIM3_IRQHandler();
            assert(!tim.CCR2 && !(tim.CCR1 && tim.CCR3));
            unsigned w = tim.CCR1 + tim.CCR3;
            assert(!w || (w >= 24 && w <= 200 && p.current.key != REST));
        }
        SysTick_Handler();
    }
    advance();
    assert(loops == 43 && p.elapsed == 600000u && p.reason == 1 && p.state == IDLE);
    assert(!peak && gpio.BRR == EN && !tim.CCR1 && !tim.CCR2 && !tim.CCR3);
    puts("PASS Player: 600 s, 43 full loops, 19200000 PWM periods, timed stop with A/B/C off");
    assert(command(0x10, NULL, 0) == OK);
    advance();
    assert(p.state == LOCAL && p.elapsed == 0 && peak == 200u * 256);
    uint8_t volume = 0;
    assert(command(0x14, &volume, 1) == OK && !peak && gpio.BRR == 0x7000u);
    for (volume = 1; volume <= 100; volume++) {
        assert(command(0x14, &volume, 1) == OK && peak && flat_drive);
        unsigned ticks = volume <= 50 ? 4u * volume : 150u + volume;
        assert(peak == ticks * 256);
    }
    check_source(LOCAL, true);
    check_source(LIVE, false);
    puts("PASS mute/resume, custom and live limits");
#endif
}
