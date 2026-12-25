/* 把实际 ToneTest 的定时器、主循环调度和故障处理连到模拟寄存器。 */
#define PLAYER_TONETEST
#include "board_mock.h"

/* 独立给出期望清单，避免固件和测试同时使用同一个错误参数。 */
#if defined(PLAYER_ENHANCED_TONETEST)
enum { DURATION = 80, STAGES = 5 };
static const unsigned widths[STAGES] = {40, 80, 120, 160, 200};
#elif defined(PLAYER_BOOSTTEST)
enum { DURATION = 80, STAGES = 5 };
static const unsigned widths[STAGES] = {120, 140, 160, 180, 200};
#elif defined(PLAYER_LEVELTEST)
enum { DURATION = 160, STAGES = 5 };
static const unsigned widths[STAGES] = {56, 72, 88, 104, 120};
#else
enum { DURATION = 200, STAGES = 3 };
static const unsigned widths[STAGES] = {24, 36, 48};
#endif

/* GPIO 的置位和清零寄存器是只写的，模拟器将写操作回放到输入寄存器。 */
static void latch(void) {
    gpio.IDR |= gpio.BSRR & 0xffffu;
    gpio.IDR &= ~((gpio.BSRR >> 16) | gpio.BRR);
    gpio.BSRR = gpio.BRR = 0;
    assert(!(gpio.IDR & (1u << 13)));
}

static void boot(uint32_t initial) {
    memset(&gpio, 0, sizeof gpio);
    memset(&gpio_a, 0, sizeof gpio_a);
    gpio.IDR = LED2 | 2;
    check_ac_outputs();
    disable_output();
    trips = tone_index = 0;
    ms = tone_wait_start = initial;
    latch();
}

static void sequence(void) {
    /* 特意让毫秒计数器在第一声中间回绕。 */
    boot(UINT32_MAX - 2100u);
    unsigned a[STAGES] = {0}, c[STAGES] = {0};
    const unsigned done = 2000 + STAGES * 1000;
    for (unsigned t = 0; t < 10000; t++) {
        tone_tick(ms);
        latch();
        assert(!trips);
        bool active = t >= 2000 && t < done && t % 1000 < DURATION;
        for (unsigned n = 0; n < 32; n++) {
            TIM3_IRQHandler();
            latch();
            assert(!tim.CCR2 && !(tim.CCR1 && tim.CCR3));
            if (active) {
                unsigned stage = t / 1000 - 2;
                assert((gpio.IDR & 0x7000u) == 0x5000u);
                assert(!(gpio.IDR & LED2));
                assert(tim.CCR3 == (n < 16 ? widths[stage] : 0));
                assert(tim.CCR1 == (n >= 16 ? widths[stage] : 0));
                a[stage] += tim.CCR3;
                c[stage] += tim.CCR1;
            } else {
                assert(!tim.CCR1 && !tim.CCR3);
                /* 最后一次预装值要等下一次更新才能结束。 */
                if (n >= 1)
                    assert(!(gpio.IDR & EN));
            }
        }
        if (t < 2000 || (t < done && t % 1000 > DURATION))
            assert(gpio.IDR & LED2);
        if (t >= done)
            assert(!(gpio.IDR & LED2));
        SysTick_Handler();
    }
    for (unsigned i = 0; i < STAGES; i++) {
        assert(a[i] == c[i] && a[i] == widths[i] * 16 * DURATION);
        printf("Stage %u: %u ticks per pulse, total A=%u C=%u\n", i + 1, widths[i], a[i], c[i]);
    }
    assert(tone_index == STAGES && !tone_width && !trips);
    ms += 600000;
    tone_tick(ms);
    latch();
    assert(!(gpio.IDR & EN));
}

static void fault_cases(void) {
    for (unsigned fault = 0; fault < 11; fault++) {
        boot(0);
        if (fault == 0) gpio.IDR &= ~2u;
        if (fault == 1) trips = RESET_FAULT;
        if (fault == 2) gpio_a.IDR = 1u << 7;
        if (fault == 3) gpio.IDR |= 1u << 13;
        ms = 2000;
        tone_tick(ms);
        latch();
        if (fault >= 4) {
            TIM3_IRQHandler();
            assert(tim.CCR3 && tone_width);
            if (fault == 4) EXTI1_IRQHandler();
            if (fault == 5) trip(LOW_VIN);
            if (fault == 6) trip(ADC_BAD);
            if (fault == 7) {
                gpio.IDR &= ~EN;
                ms += 2;
                tone_tick(ms);
            }
            if (fault == 8) {
                /* 不再调用 TIM3 中断和主循环，单独运行 SysTick。 */
                for (int i = 0; i < DURATION + 1; i++) SysTick_Handler();
                assert(tone_width);
                SysTick_Handler();
            }
            if (fault == 9 || fault == 10) {
                /* 在 C 相脉冲期间分别模拟 ENC 掉电或 ENB 异常置位。 */
                for (int i = 0; i < 16; i++) TIM3_IRQHandler();
                assert(tim.CCR1 && !tim.CCR2 && !tim.CCR3);
                if (fault == 9) gpio.IDR &= ~(1u << 12);
                else gpio.IDR |= 1u << 13;
                ms += 2;
                tone_tick(ms);
            }
        }
        latch();
        assert(trips && !tone_width && !(gpio.IDR & EN) && !tim.CCR3 && !tim.CCR2 && !tim.CCR1);
        gpio.IDR |= 2;
        unsigned flashes = 0;
        for (ms = 8000; ms < 12000; ms++) {
            bool off = gpio.IDR & LED2;
            tone_tick(ms);
            TIM3_IRQHandler();
            latch();
            if (off && !(gpio.IDR & LED2)) flashes++;
            assert(!(gpio.IDR & EN) && !tone_width);
        }
        /* 故障前 LED 可能已经点亮，直接检查编码与周期末的熄灭状态。 */
        const unsigned expected[] = {2, 5, 6, 6, 2, 3, 4, 6, 6, 6, 6};
        assert(tone_fault_code(trips) == expected[fault]);
        assert((gpio.IDR & LED2) && (flashes == expected[fault] || flashes + 1 == expected[fault]));
    }
}

/* 每档都注入一次 nFAULT，故障后即使输入恢复也不能升档或重新发声。 */
static void trip_at_each_stage(void) {
    for (unsigned stage = 0; stage < STAGES; stage++) {
        boot(0);
        for (unsigned t = 0; t < 8500; t++) {
            tone_tick(ms);
            latch();
            if (t == 2000 + 1000 * stage + DURATION / 2) {
                assert(tone_width == widths[stage]);
                EXTI1_IRQHandler();
                latch();
                assert(trips == DRIVER);
            }
            for (int i = 0; i < 32; i++) TIM3_IRQHandler();
            latch();
            if (trips) {
                assert(tone_index == stage + 1 && !(gpio.IDR & EN));
                assert(!tone_width && !tim.CCR3 && !tim.CCR2 && !tim.CCR1);
            }
            SysTick_Handler();
        }
        assert(trips == DRIVER);
    }
}

int main(void) {
    sequence();
    fault_cases();
    trip_at_each_stage();
    printf("PASS 1 kHz x %u ms x %u, no repeat, balanced A/C, B off, timeout, wrap, 11 faults + nFAULT at every stage\n",
           (unsigned)DURATION, (unsigned)STAGES);
}
