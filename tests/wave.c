#include "board_mock.h"
Player p;

void start_player(void) {
    assert(0);
}

void advance(void) {
    assert(0);
}

void poll_uart(void) {
    assert(0);
}

#ifdef PLAYER_SELFTEST
/* 用相同的寄存器桩验证自检镜像。记录 BSRR 写入，防止自检误开使能。 */
int main(void) {
    gpio.IDR = 2;
    tim.CCER = 0x111;
    diagnostic_pins();
    assert(!tim.CCER && (gpio_a.CRL >> 24) == 0x22);
    assert(gpio_a.BRR == 0xc0 && gpio.BRR == (EN | 1u));
    assert((gpio.CRL & 0x00f0000fu) == 0x00200002u);
    assert(diagnostic_code(0, 3) == 1);
    assert(diagnostic_code(DRIVER | LOW_VIN, 3) == 2);
    assert(diagnostic_code(LOW_VIN, 3) == 3);
    assert(diagnostic_code(ADC_BAD, 3) == 4);
    assert(diagnostic_code(RESET_FAULT, 3) == 5);
    assert(diagnostic_code(0, 1) == 6);
    for (int key = 55; key <= 96; key++) {
        sound((Note){key, 104, 375}, DEFAULT_VOLUME);
        assert(gpio.BRR == EN && !(gpio.BSRR & EN));
        for (int j = 0; j < 12000; j++)
            TIM3_IRQHandler();
        assert(pulse_seen == 3 && !tim.CCER && !(gpio.BSRR & EN));
        pulse_seen = 0;
    }
    /* 从开机一秒后开始检查 6 组灯码的每一毫秒。 */
    const uint8_t flags[] = {0, DRIVER, LOW_VIN, ADC_BAD, RESET_FAULT, 0};
    for (unsigned t = 0; t < 25000; t++) {
        unsigned group = t < 1000 ? 0 : (t - 1000) / 4000;
        unsigned offset = t < 1000 ? 4000 : (t - 1000) % 4000;
        if (!offset) {
            trips = flags[group];
            pulse_seen = group == 5 ? 0 : 3;
        }
        gpio.BSRR = gpio.BRR = 0;
        diagnostic_tick(t);
        bool on = offset / 400 < group + 1 && offset % 400 < 200;
        assert(gpio.BRR == (on ? LED2 : 0) && gpio.BSRR == (on ? 0 : LED2));
    }
    puts("PASS SelfTest: PWM pins low, CCER off, no EN set, 42 pitches, 6 LED codes");
}
#else
/* 以旧版首音验证普通音源的累计脉冲宽度。每次从同一初相位开始，
 * A、C 分开统计，防止某个方向未输出时总量仍然通过。 */
static void first_note(unsigned volume, unsigned ticks[2]) {
    silence();
    phase = 0;
    sound((Note){62, 104, 375}, volume);
    for (unsigned i = 0; i < 375u * 32u; ++i) {
        TIM3_IRQHandler();
        assert(!tim.CCR2 && !(tim.CCR1 && tim.CCR3));
        assert(tim.CCR1 <= 48 && tim.CCR3 <= 48);
        ticks[0] += tim.CCR3;
        ticks[1] += tim.CCR1;
    }
    TIM3_IRQHandler();
    assert(!tim.CCR1 && !tim.CCR2 && !tim.CCR3 && gpio.BRR == 0x7000);
}

int main(void) {
    gpio.IDR = 2;
    check_ac_outputs();
    unsigned previous[2] = {0}, current[2] = {0};
    first_note(12, previous);
    first_note(100, current);
    assert(DEFAULT_VOLUME == 50);
    for (int i = 0; i < 2; i++) {
        assert(current[i] > 8 * previous[i] && current[i] < 9 * previous[i]);
    }
    printf("D4 375 ms high ticks per 24000000: 12/100 A=%u C=%u, 100/100 A=%u C=%u\n",
           previous[0], previous[1], current[0], current[1]);
    for (int key = 55; key <= 96; key++) {
        double hz = 440 * pow(2, (key - 69) / 12.0);
        assert(fabs(hz - melody_step[key - 55] * 32000.0 / 4294967296.0) < 0.00001);
        for (int level = 1; level <= 100; level += 11) {
            phase = 0;
            silence();
            sound((Note){key, 104, 1000}, level);
            assert(gpio.BSRR == 0x20005000u);
            long a = 0, c = 0;
            for (int sample = 0; sample < 32000; sample++) {
                TIM3_IRQHandler();
                assert(tim.CCR2 == 0 && (!tim.CCR1 || !tim.CCR3));
                assert(tim.CCR1 <= 48 && tim.CCR3 <= 48);
                a += tim.CCR3;
                c += tim.CCR1;
            }
            assert(a > 0 && c > 0);
            TIM3_IRQHandler();
            assert(!tim.CCR1 && !tim.CCR2 && !tim.CCR3 && !peak && gpio.BRR == EN);
        }
    }
    /* 极短乐句中每次静音若都把相位复位，会使所有脉冲落到同一方向。 */
    phase = 0;
    long sumA = 0, sumC = 0;
    for (int i = 0; i < 1000; i++) {
        sound((Note){55, 127, 2}, 100);
        for (int j = 0; j < 64; j++) {
            TIM3_IRQHandler();
            sumA += tim.CCR3;
            sumC += tim.CCR1;
        }
        sound((Note){REST, 0, 2}, 100);
    }
    printf("Short notes A=%ld C=%ld\n", sumA, sumC);
    fflush(stdout);
    assert(labs(sumA - sumC) * 20 < sumA + sumC);
    sound((Note){69, 104, 500}, 30);
    EXTI1_IRQHandler();
    assert(gpio.BRR == EN && !peak && (trips & DRIVER));
    gpio.BSRR = 0;
    sound((Note){69, 104, 500}, 100);
    assert(!gpio.BSRR && !peak);
    puts("PASS TIM3: all 42 pitches, 10 levels, pulse limits, repeated short notes, EXTI lock");
}
#endif
