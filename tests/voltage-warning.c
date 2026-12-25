#include "board_mock.h"
Player p;
void start_player(void) { assert(0); }
void advance(void) { assert(0); }
void poll_uart(void) { assert(0); }

/* 模拟正常 5 ms 采样周期，直接执行正式固件中的同一低压提醒逻辑。 */
static void sample_for(uint16_t mv, uint32_t first, unsigned duration) {
    for (unsigned elapsed = 0; elapsed <= duration; elapsed += 5u)
        voltage_warning_sample(mv, first + elapsed, true);
}

int main(void) {
    check_ac_outputs();
    sample_for(3499, 0, 1995);
    assert(!low_voltage_warning);
    voltage_warning_sample(3499, 2000, true);
    assert(low_voltage_warning);
    voltage_warning_tick(2000);
    assert(gpio.BRR == LED2);
    voltage_warning_tick(2250);
    assert(gpio.BSRR == LED2);
    sample_for(3600, 2005, 2500);
    assert(low_voltage_warning);
    sample_for(3601, 4510, 1995);
    assert(low_voltage_warning);
    voltage_warning_sample(3601, 6510, true);
    assert(!low_voltage_warning);
    voltage_warning_tick(6510);
    assert(gpio.BSRR == LED2);

    sample_for(3499, 6515, 1500);
    voltage_warning_sample(3500, 8020, true);
    sample_for(3499, 8025, 1995);
    assert(!low_voltage_warning);
    voltage_warning_sample(0, 10025, false);
    sample_for(3499, 10030, 1000);
    voltage_warning_sample(3499, 13000, true); /* 长时间未采样，应重新开始计时。 */
    assert(!low_voltage_warning);
    sample_for(3499, 13005, 1995);
    assert(low_voltage_warning);
    sample_for(3601, 15005, 1500);
    voltage_warning_sample(3599, 16510, true);
    sample_for(3601, 16515, 1995);
    assert(low_voltage_warning);
    voltage_warning_sample(3601, 18515, true);
    assert(!low_voltage_warning);

    /* uint32_t 的毫秒计数跨回绕，连续计时仍成立。 */
    uint32_t start = UINT32_MAX - 1000u;
    sample_for(3499, start, 1995);
    assert(!low_voltage_warning);
    voltage_warning_sample(3499, start + 2000u, true);
    assert(low_voltage_warning);
    puts("PASS LED2: thresholds, continuous 2s, hysteresis, invalid sample, sample gap, wrap, blink polarity");
    return 0;
}
