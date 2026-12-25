/* 使用真实调度代码与寄存器模型检查增强版。此测试不接设备，不测电流或温升。 */
#define flash_ptr physical_flash_ptr
#include "board_mock.h"
#undef flash_ptr

static uint8_t flash_data[12288];
const uint8_t *flash_ptr(uint32_t address) {
    assert(address >= 0x08005000u && address < 0x08008000u);
    return flash_data + (address - 0x08005000u);
}

/* 模拟此前已保存的有效 Flash 记录，检验增强版读取旧歌曲和高音量配置后的上电行为。 */
static void saved_record(uint8_t *header, const uint8_t *data, unsigned bytes) {
    memset(header, 0, 32);
    memcpy(header + 32, data, bytes);
    put32(header, 0x314d424cu);
    put32(header + 4, 1);
    put16(header + 8, bytes);
    put32(header + 12, crc32(data, bytes));
    put32(header + 16, crc32(header, 16));
    put16(header + 30, 0x51a7);
}

int main(void) {
    memset(flash_data, 255, sizeof flash_data);
    gpio.IDR = 2;
    check_ac_outputs();
    start_player();
#ifdef PLAYER_ENHANCED_TRIAL
    assert(p.state == IDLE && p.cfg.volume == 25 && p.cfg.minutes == 1 && !peak && gpio.BRR == EN);
    assert(command(0x10, NULL, 0) == OK);
    advance();
    assert(p.state == LOCAL && flat_drive && peak == 100u * 256u);
#else
    assert(p.state == LOCAL && p.cfg.volume == 50 && p.cfg.minutes == 10 && !peak);
    advance();
    assert(p.current.key == 74 && flat_drive && peak == 200u * 256u);
#endif
    assert(command(0x13, NULL, 0) == OK && !peak);
    const uint8_t saved_song[] = {81, 127, 44, 1}, saved_config[] = {100, 7};
    saved_record(flash_data, saved_song, sizeof saved_song);
    saved_record(flash_data + 0x2800, saved_config, sizeof saved_config);
    start_player();
#ifdef PLAYER_ENHANCED_TRIAL
    assert(p.custom && p.state == IDLE && p.cfg.volume == 25 && p.cfg.minutes == 1 && !peak);
    assert(p.song[0].key == 81 && gpio.BRR == EN);
#else
    /* 正式版自动播放保存的用户曲，保留保存音量和定时，并在达到定时后停机。 */
    assert(p.custom && p.state == LOCAL && p.cfg.volume == 100 && p.cfg.minutes == 7 && !peak);
    assert(p.song[0].key == 81);
    advance();
    assert(p.current.key == 81 && peak == 200u * 256u && p.left == 300);
    ms += 300;
    advance();
    assert(p.state == LOCAL && p.current.key == 81 && p.left == 300 && p.elapsed == 300);
    ms += 420000u - 300u;
    advance();
    assert(p.state == IDLE && p.reason == 1 && !peak && gpio.BRR == EN);
#endif

    const unsigned levels[] = {25, 50, 100};
    p.state = LIVE;
    for (unsigned key = 55; key <= 96; key++) {
        unsigned ceiling = key < 60 ? 24 : (key >= 74 && key <= 86 ? 200 : 120);
        for (unsigned i = 0; i < sizeof levels / sizeof levels[0]; i++) {
            unsigned level = levels[i], maximum = (ceiling * level + 99) / 100;
            unsigned limit = key < 60 ? 48 : (maximum < 24 ? 24 : maximum);
            silence();
            phase = 0;
            sound((Note){key, 127, 375}, level);
            assert(flat_drive == (key >= 60));
            assert(peak == (ceiling * level * 256u + 99) / 100u);
            unsigned a = 0, c = 0, max = 0;
            for (unsigned sample = 0; sample < 12000; sample++) {
                TIM3_IRQHandler();
                assert(!tim.CCR2 && !(tim.CCR1 && tim.CCR3));
                unsigned w = tim.CCR3 + tim.CCR1;
                assert(!w || (w >= 24 && w <= limit));
                if (w > max) max = w;
                a += tim.CCR3;
                c += tim.CCR1;
            }
            assert(a && c && max <= 200);
            TIM3_IRQHandler();
            assert(!peak && !tim.CCR1 && !tim.CCR2 && !tim.CCR3 && gpio.BRR == EN);
            if (key == 74) printf("Enhanced D5 level %u: max %u ticks, A=%u C=%u\n", level, max, a, c);
        }
    }

    /* 相同音源在 Flash 用户曲模式使用同一上限；故障后拒绝再次开启使能。 */
    p.state = LOCAL;
    p.custom = true;
    sound((Note){81, 127, 100}, 50);
    assert(flat_drive && peak == 100u * 256u);
    EXTI1_IRQHandler();
    assert(trips == DRIVER && !peak && gpio.BRR == EN);
    sound((Note){81, 127, 100}, 100);
    assert(!peak && !tim.CCR1 && !tim.CCR3);
#ifdef PLAYER_ENHANCED_TRIAL
    puts("PASS Enhanced Trial: idle boot, initial limit, 42 pitches x 3 levels, live/local drive, fault shutdown");
#else
    puts("PASS Enhanced Release: automatic playback, saved settings, loop and timer, 42 pitches x 3 levels, live/local drive, fault shutdown");
#endif
}
