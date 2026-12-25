#include "player.h"
#define SONG_A 0x08005000u
#define SONG_B 0x08006400u
#define CFG_A 0x08007800u
#define CFG_B 0x08007c00u
#define MAGIC 0x314d424cu
#define VALID 0x51a7
#ifdef PLAYER_HIGH_GAIN
/* 高增益版保存带有音量刻度标记的四字节配置，旧两字节配置只在读取时换算。 */
#ifdef PLAYER_HIGH_GAIN_HALF
#define CONFIG_TAG 0x4848u
#define FULL_GAIN_CONFIG_TAG 0x4847u
#else
#define CONFIG_TAG 0x4847u
#endif
#endif
/* 头部占 32 字节。末尾有效标志独立半字写入，掉电时旧区仍然可读。 */
static uint32_t target, expected, active, settings;
static unsigned total, written;

uint32_t crc32(const void *ptr, unsigned n) {
    const uint8_t *v = ptr;
    uint32_t c = ~0u;
    while (n--) {
        c ^= *v++;
        for (int i = 0; i < 8; i++)
            c = (c >> 1) ^ ((c & 1) ? 0xedb88320u : 0u);
    }
    return ~c;
}

static bool good(uint32_t a, bool config) {
    const uint8_t *h = flash_ptr(a);
    unsigned bytes = get16(h + 8);
    if (get32(h) != MAGIC || get16(h + 30) != VALID || crc32(h, 16) != get32(h + 16))
        return false;
    if (config) {
#ifdef PLAYER_HIGH_GAIN
        if (bytes != 2 && bytes != 4)
            return false;
        if (bytes == 4 && get16(h + 34) != CONFIG_TAG
#ifdef PLAYER_HIGH_GAIN_HALF
            && get16(h + 34) != FULL_GAIN_CONFIG_TAG
#endif
        )
            return false;
#else
        if (bytes != 2)
            return false;
#endif
    } else if (!bytes || bytes > MAX_NOTES * 4 || bytes % 4)
        return false;
    if (crc32(h + 32, bytes) != get32(h + 12))
        return false;
    if (config)
        return h[32] <= 100 && h[33] && h[33] <= 10;
    return valid_notes(h + 32, bytes / 4);
}

static uint32_t latest(uint32_t a, uint32_t b, bool config) {
    if (!good(a, config))
        return good(b, config) ? b : 0;
    if (!good(b, config))
        return a;
    return (int32_t)(get32(flash_ptr(b) + 4) - get32(flash_ptr(a) + 4)) > 0 ? b : a;
}

static void load_song(void) {
    active = latest(SONG_A, SONG_B, false);
    if (active) {
        const uint8_t *h = flash_ptr(active);
        p.song = (const Note *)(const void *)(h + 32);
        p.size = get16(h + 8) / 4;
        p.hash = get32(h + 12);
        p.custom = 1;
    }
}

void load_saved(void) {
    load_song();
    settings = latest(CFG_A, CFG_B, true);
    if (settings) {
        const uint8_t *h = flash_ptr(settings);
        memcpy(&p.cfg, h + 32, 2);
#ifdef PLAYER_HIGH_GAIN_HALF
        /* 旧刻度配置只恢复定时；升级后的初始音量固定为用户要求的 50 档。 */
        if (get16(h + 8) != 4 || get16(h + 34) != CONFIG_TAG)
            p.cfg.volume = DEFAULT_VOLUME;
#elif defined(PLAYER_HIGH_GAIN)
        if (get16(h + 8) == 2)
            p.cfg.volume /= 5u;
#endif
    }
}

static bool seal(uint32_t addr, uint32_t previous, unsigned bytes, uint32_t hash) {
    uint8_t h[20] = {0};
    uint16_t valid = VALID;
    put32(h, MAGIC);
    put32(h + 4, previous ? get32(flash_ptr(previous) + 4) + 1 : 1);
    put16(h + 8, (uint16_t)bytes);
    put32(h + 12, hash);
    put32(h + 16, crc32(h, 16));
    return !trips && flash_write(addr, h, sizeof h) && !memcmp(h, flash_ptr(addr), 20) && !trips &&
           flash_write(addr + 30, &valid, 2);
}

int begin_upload(uint16_t count, uint32_t hash) {
    target = active == SONG_A ? SONG_B : SONG_A;
    expected = hash;
    total = count * 4u;
    written = 0;
    for (unsigned page = 0; page < 5; page++)
        if (trips || !erase_page(target + page * 1024))
            return IO_FAIL;
    return OK;
}

int upload(uint16_t offset, const uint8_t *data, unsigned n) {
    if (offset != written || n > total - written)
        return ORDER;
    if (!valid_notes(data, n / 4))
        return BAD_ARG;
    if (!flash_write(target + 32 + written, data, n))
        return IO_FAIL;
    written += n;
    return OK;
}

int commit(void) {
    if (total != written || crc32(flash_ptr(target) + 32, total) != expected)
        return BROKEN;
    if (!seal(target, active, total, expected) || !good(target, false))
        return IO_FAIL;
    /* 换曲不得覆盖还未保存到参数页的实时音量或定时。 */
    load_song();
    return OK;
}

int save_cfg(void) {
    uint32_t dest = settings == CFG_A ? CFG_B : CFG_A;
#ifdef PLAYER_HIGH_GAIN
    uint8_t data[] = {p.cfg.volume, p.cfg.minutes, (uint8_t)CONFIG_TAG, (uint8_t)(CONFIG_TAG >> 8)};
#else
    uint8_t data[] = {p.cfg.volume, p.cfg.minutes};
#endif
    if (settings && get16(flash_ptr(settings) + 8) == sizeof data &&
        !memcmp(flash_ptr(settings) + 32, data, sizeof data))
        return OK;
    uint32_t hash = crc32(data, sizeof data);
    if (!erase_page(dest) || !flash_write(dest + 32, data, sizeof data) ||
        crc32(flash_ptr(dest) + 32, sizeof data) != hash || !seal(dest, settings, sizeof data, hash) ||
        !good(dest, true))
        return IO_FAIL;
    settings = dest;
    return OK;
}
