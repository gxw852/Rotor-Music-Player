/* 验证 20 档与原增强版满档的对应关系，以及 32 位增益、最大脉宽和故障停机。 */
#define flash_ptr physical_flash_ptr
#include "board_mock.h"
#undef flash_ptr

static uint8_t flash_data[12288];
#ifdef PLAYER_HIGH_GAIN_HALF
enum { SCALE_DENOM = 40, EXPECTED_DEFAULT = 50, MAX_TICKS = 500 };
#else
enum { SCALE_DENOM = 20, EXPECTED_DEFAULT = 20, MAX_TICKS = 1000 };
#endif
const uint8_t *flash_ptr(uint32_t address) {
    assert(address >= 0x08005000u && address < 0x08008000u);
    return flash_data + (address - 0x08005000u);
}

static unsigned check_note(unsigned key, unsigned level, unsigned velocity, unsigned ceiling, bool flat) {
    silence();
    phase = 0;
    sound((Note){key, velocity, 375}, level);
    /* 按独立的比例公式计算 Q8 增益。 */
    uint32_t expected = (level * ceiling * velocity * 256u + SCALE_DENOM * 127u - 1u) / (SCALE_DENOM * 127u);
    assert(peak == expected && flat_drive == flat);
    unsigned limit = (expected + 255u) / 256u;
    unsigned minimum = flat ? 24 : 48;
    if (limit < minimum) limit = minimum;
    unsigned max = 0, a = 0, c = 0;
    for (unsigned i = 0; i < 375u * 32u; i++) {
        TIM3_IRQHandler();
        assert(!tim.CCR2 && !(tim.CCR1 && tim.CCR3));
        unsigned w = tim.CCR1 + tim.CCR3;
        assert(!w || (w >= 24 && w <= limit && w <= MAX_TICKS));
        if (w > max) max = w;
        a += tim.CCR3;
        c += tim.CCR1;
    }
    assert(a && c);
    TIM3_IRQHandler();
    assert(!peak && !tim.CCR1 && !tim.CCR2 && !tim.CCR3 && gpio.BRR == EN);
    return max;
}

int main(void) {
    memset(flash_data, 255, sizeof flash_data);
    gpio.IDR = 2;
    check_ac_outputs();
    start_player();
    assert((unsigned)DEFAULT_VOLUME == (unsigned)EXPECTED_DEFAULT && p.cfg.volume == EXPECTED_DEFAULT &&
           p.state == LOCAL && p.cfg.minutes == 10);
    advance();
    assert(p.current.key == 74 && peak == EXPECTED_DEFAULT * 200u * 256u / SCALE_DENOM);
    assert(command(0x13, NULL, 0) == OK);

    const unsigned levels[] = {1, 10, 20, 21, 40, 50, 60, 70, 80, 100};
    p.state = LIVE;
    for (unsigned key = 55; key <= 96; key++) {
        unsigned ceiling = key < 60 ? 24 : (key >= 74 && key <= 86 ? 200 : 120);
        for (unsigned i = 0; i < sizeof levels / sizeof levels[0]; i++) {
            unsigned max = check_note(key, levels[i], 127, ceiling, key >= 60);
            if (key == 74 && levels[i] >= 20)
                printf("D5 new level %u: max %u / 2000 ticks\n", levels[i], max);
        }
        check_note(key, 100, 110, ceiling, key >= 60);
    }
    assert(check_note(74, EXPECTED_DEFAULT, 127, 200, true) == EXPECTED_DEFAULT * 200u / SCALE_DENOM);
    assert(check_note(74, 100, 127, 200, true) == MAX_TICKS);
    p.state = LOCAL;
    p.custom = false;
    assert(check_note(81, EXPECTED_DEFAULT, 127, 200, true) == EXPECTED_DEFAULT * 200u / SCALE_DENOM);
    assert(check_note(81, 100, 127, 200, true) == MAX_TICKS);
    p.custom = true;
    assert(check_note(74, 100, 127, 200, true) == MAX_TICKS);

    sound((Note){74, 127, 1000}, 100);
    assert(peak == MAX_TICKS * 256u);
    for (unsigned i = 0; i < 4000; i++) TIM3_IRQHandler();
    EXTI1_IRQHandler();
    assert(trips == DRIVER && !peak && !tim.CCR1 && !tim.CCR3 && gpio.BRR == EN);
    sound((Note){74, 127, 1000}, 100);
    assert(!peak && !tim.CCR1 && !tim.CCR3);
    printf("PASS High Gain: max %u ticks, default %u, 42 pitches, 32-bit gain, A/C exclusivity and fault stop\n",
           MAX_TICKS, EXPECTED_DEFAULT);
}
