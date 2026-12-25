/* 同一音高、力度及初始相位下，对比旧增强 100 档和新版 20 档的逐载波输出。 */
#include "board_mock.h"
Player p;
void start_player(void) { assert(0); }
void advance(void) { assert(0); }
void poll_uart(void) { assert(0); }

static void trace_note(FILE *file, unsigned key, unsigned velocity, unsigned level) {
    silence();
    phase = 0;
    sound((Note){key, velocity, 375}, level);
    for (unsigned i = 0; i < 375u * 32u; i++) {
        TIM3_IRQHandler();
        assert(!tim.CCR2 && !(tim.CCR1 && tim.CCR3) && tim.CCR1 <= 1000 && tim.CCR3 <= 1000);
        uint16_t pair[] = {(uint16_t)tim.CCR3, (uint16_t)tim.CCR1};
        assert(fwrite(pair, sizeof pair[0], 2, file) == 2);
    }
}

int main(int argc, char **argv) {
    assert(argc == 2 || argc == 3);
#ifdef PLAYER_HIGH_GAIN
    unsigned level = 20;
#else
    unsigned level = 100;
#endif
    if (argc == 3)
        level = strtoul(argv[2], NULL, 10);
    assert(level <= 100);
    gpio.IDR = 2;
    check_ac_outputs();
    FILE *file = fopen(argv[1], "wb");
    assert(file);
    const unsigned velocities[] = {64, 110, 127};
    p.state = LIVE;
    for (unsigned key = 55; key <= 96; key++)
        for (unsigned i = 0; i < sizeof velocities / sizeof velocities[0]; i++)
            trace_note(file, key, velocities[i], level);
    p.state = LOCAL;
    p.custom = false;
    for (unsigned key = 74; key <= 86; key++)
        trace_note(file, key, 127, level);
    assert(fclose(file) == 0);
}
