#include "player.h"
#include "stm32f1xx.h"
/* board3：PB14/13/12 依次控制 A/B/C。BSRR 高 16 位清零，低 16 位置位。
 * 每次开启 A、C 时一并清 ENB；停机仍关闭全部三相。 */
#define EN_AC ((1u << 14) | (1u << 12))
#define EN_B (1u << 13)
#define EN (EN_AC | EN_B)
#define ENABLE_AC ((EN_B << 16) | EN_AC)
#define FAULT_HIGH (GPIOB->IDR & 2u)
#define VIN_MIN_MV 3450u
/* 首次上板的试验限制，不能替代电流采样。载波周期 2000 tick。
 * 低音时绕组阻抗可能更低，限制再减半，量产前必须实测。 */
#define PEAK_TICKS 48u
#if defined(PLAYER_HIGH_GAIN) && !defined(PLAYER_ENHANCED)
#error "High gain requires the enhanced pitch-dependent drive profile"
#endif
#if defined(PLAYER_HIGH_GAIN_HALF) && !defined(PLAYER_HIGH_GAIN)
#error "Half range requires the high gain drive profile"
#endif
/* 200 / 64 MHz = 3.125 us。试播版的硬上限等于中点，禁止带入更高档。 */
#define MID_TICKS 200u
#if defined(PLAYER_BIRTHDAY_TRIAL) || defined(PLAYER_ENHANCED)
#define BIRTHDAY_TICKS MID_TICKS
#else
/* 常规版上半程每档只加 1 tick。最高 250，Q8 增益可放入 uint16_t。 */
#define BIRTHDAY_TICKS 250u
#endif
#if (defined(PLAYER_LEVELTEST) || defined(PLAYER_BOOSTTEST) || defined(PLAYER_ENHANCED_TONETEST)) && !defined(PLAYER_TONETEST)
#error "Volume tests require the one-shot ToneTest scheduler"
#endif
#if (defined(PLAYER_LEVELTEST) + defined(PLAYER_BOOSTTEST) + defined(PLAYER_ENHANCED_TONETEST)) > 1
#error "Select only one volume test"
#endif
#if defined(PLAYER_SELFTEST) && defined(PLAYER_TONETEST)
#error "Select only one test target"
#endif
volatile uint8_t trips;
uint16_t millivolts;
#ifndef PLAYER_TONETEST
static volatile uint32_t ms, phase, step;
#ifdef PLAYER_HIGH_GAIN
/* Q8 增益最大为 1000×256，使用 32 位，避免在大于 255 tick 时回绕。 */
typedef uint32_t DriveGain;
#else
typedef uint16_t DriveGain;
#endif
static volatile DriveGain peak, amplitude;
static volatile bool flat_drive;
static volatile uint16_t residual[2];
static volatile uint32_t remaining_samples;
#else
static volatile uint32_t ms;
#endif
#define LED2 (1u << 5)
#if !defined(PLAYER_SELFTEST) && !defined(PLAYER_TONETEST)
/* 正式播放器低压提醒独立于 3450 mV 锁停保护。两个阈值分别连续满足 2 s 才切换状态，避免负载波动反复闪烁。 */
static bool low_voltage_warning, voltage_pending;
static uint32_t voltage_since, voltage_last, voltage_blink_start;
static void voltage_warning_sample(uint16_t mv, uint32_t now, bool valid) {
    bool qualifies = valid && (low_voltage_warning ? mv > 3600u : mv < 3500u);
    /* 正常每 5 ms 采样。过长的采样中断或无效读数都不能计为连续满足阈值。 */
    if (!qualifies || now - voltage_last > 100u)
        voltage_pending = false;
    voltage_last = now;
    if (!qualifies)
        return;
    if (!voltage_pending) {
        voltage_pending = true;
        voltage_since = now;
    } else if (now - voltage_since >= 2000u) {
        low_voltage_warning = !low_voltage_warning;
        voltage_blink_start = now;
        voltage_pending = false;
    }
}

/* PB5 为低电平点亮；提醒期间 250 ms 亮、250 ms 灭，恢复后保持熄灭。 */
static void voltage_warning_tick(uint32_t now) {
    if (low_voltage_warning && (now - voltage_blink_start) % 500u < 250u)
        GPIOB->BRR = LED2;
    else
        GPIOB->BSRR = LED2;
}
#endif
#ifdef PLAYER_SELFTEST
/* 仅供板上无驱动自检。记录中断中实际算出的两个方向的非零比较值。 */
static volatile unsigned pulse_seen;
#endif
#ifdef PLAYER_TONETEST
/* 短音测试均只执行一次，不接收串口指令或读取 Flash 音量。 */
#if defined(PLAYER_ENHANCED_TONETEST)
/* 增强版的分档短音，从较低的脉宽开始，单声仅 80 ms，初步检查驱动与发声强度。 */
enum { TONE_MS = 80 };
static const uint8_t tone_widths[] = {40, 80, 120, 160, MID_TICKS};
#elif defined(PLAYER_BOOSTTEST)
/* 第一档沿用 LevelTest 末档，后续每档增加 20/2000，缩短单次激励。
 * 仅在独立短测固件中使用，不能将这些数值直接用于循环播放。 */
enum { TONE_MS = 80 };
static const uint8_t tone_widths[] = {120, 140, 160, 180, MID_TICKS};
#elif defined(PLAYER_LEVELTEST)
/* 对比时只改变 PWM 比较值，音高、载波和时长相同。第一档对应旧版生日歌
 * 的峰值脉宽，末档为本次短测上限，不把它作为连续播放的功率额定值。 */
enum { TONE_MS = 160 };
static const uint8_t tone_widths[] = {56, 72, 88, 104, 120};
#else
enum { TONE_MS = 200 };
static const uint8_t tone_widths[] = {24, 36, PEAK_TICKS};
#endif
enum { TONE_SLOTS = 32 * TONE_MS, TONE_BAD = 32 };
static volatile uint16_t tone_width, tone_slot;
static volatile uint32_t tone_started;
static unsigned tone_index;
static uint32_t tone_wait_start;
#endif
static volatile uint8_t rx[512];
static volatile unsigned ri, wi;
static volatile uint8_t tx[128];
static volatile unsigned tr, tw;
uint32_t SystemCoreClock = 64000000u;
#ifndef PLAYER_TONETEST
static const uint32_t melody_step[] = {
    26306368u,  27870626u,  29527900u,  31283720u,  33143947u,  35114789u,  37202823u,  39415018u,
    41758757u,  44241862u,  46872620u,  49659811u,  52612737u,  55741253u,  59055800u,  62567441u,
    66287895u,  70229578u,  74405646u,  78830036u,  83517514u,  88483724u,  93745240u,  99319622u,
    105225474u, 111482506u, 118111601u, 125134882u, 132575789u, 140459156u, 148811292u, 157660072u,
    167035027u, 176967447u, 187490479u, 198639243u, 210450947u, 222965012u, 236223201u, 250269764u,
    265151578u, 280918312u

};
static const uint8_t quarter[] = {0,   6,   13,  19,  25,  31,  37,  44,  50,  56,  62,  68,  74,
                                  80,  86,  92,  98,  103, 109, 115, 120, 126, 131, 136, 142, 147,
                                  152, 157, 162, 167, 171, 176, 180, 185, 189, 193, 197, 201, 205,
                                  208, 212, 215, 219, 222, 225, 228, 231, 233, 236, 238, 240, 242,
                                  244, 246, 247, 249, 250, 251, 252, 253, 254, 254, 255, 255, 255};

#endif
uint32_t now_ms(void) {
    return ms;
}

#ifndef PLAYER_TONETEST
#ifdef PLAYER_BIRTHDAY_TRIAL
static void disable_output(void);
#endif
void SysTick_Handler(void) {
    ms++;
#ifdef PLAYER_BIRTHDAY_TRIAL
    /* 从启动计时，正常 13.7 秒已经结束。主循环卡住也不持续激励。 */
    if (ms == 14000u && peak) {
        uint32_t mask = __get_PRIMASK();
        __disable_irq();
        trips |= CLOCK_BAD;
        disable_output();
        __set_PRIMASK(mask);
    }
#endif
}
#endif

void SystemInit(void) {
    /* 复位后默认使用 HSI 8 MHz。先设置等待周期，再切换到 HSI/2 × 16。 */
    SCB->VTOR = FLASH_BASE;
    FLASH->ACR = FLASH_ACR_PRFTBE | 2;
    RCC->CFGR = (4u << 8) | (2u << 14) | (14u << 18);
    RCC->CR |= RCC_CR_PLLON;
    while (!(RCC->CR & RCC_CR_PLLRDY)) {
    }
    RCC->CFGR |= 2;
    while ((RCC->CFGR & 12) != 8) {
    }
}

static void disable_output(void) {
    GPIOB->BRR = EN;
#ifdef PLAYER_TONETEST
    tone_width = 0;
#else
    peak = amplitude = 0;
    step = 0;
    remaining_samples = residual[0] = residual[1] = 0;
#endif
    TIM3->CCR3 = TIM3->CCR2 = TIM3->CCR1 = 0;
}

void silence(void) {
    uint32_t mask = __get_PRIMASK();
    __disable_irq();
    disable_output();
    /* 保留 DDS 相位。每次休止后都从正半周起音，会让重复短音只激励同一方向。
     * 使能和比较值仍立即归零，静音期间不产生脉冲。 */
    __set_PRIMASK(mask);
}

void EXTI1_IRQHandler(void) {
    GPIOB->BRR = EN;
    trips |= DRIVER;
    disable_output();
    EXTI->PR = 2;
}

void HardFault_Handler(void) {
    GPIOB->BRR = EN;
    while (1) {
    }
}

static void trip(uint8_t f) {
    __disable_irq();
    trips |= f;
    disable_output();
    __enable_irq();
}

#ifdef PLAYER_TONETEST
void SysTick_Handler(void) {
    ms++;
    /* 独立于主循环的第二道超时。TIM3 不再产生更新中断时也要拉低 EN。 */
    if (tone_width && ms - tone_started >= TONE_MS + 2u) {
        uint32_t mask = __get_PRIMASK();
        __disable_irq();
        trips |= TONE_BAD;
        disable_output();
        __set_PRIMASK(mask);
    }
}

/* 32 kHz 载波，16 个周期给 A，16 个周期给 C。每毫秒两相各 16 个脉冲。
 * TIM3 比较值使用预装载，最后先预装零，再等一次更新才关 EN。 */
void TIM3_IRQHandler(void) {
    TIM3->SR = 0;
    uint16_t width = tone_width;
    if (trips || !width)
        return;
    unsigned slot = tone_slot++;
    if (slot < TONE_SLOTS) {
        TIM3->CCR3 = (slot & 16u) ? 0 : width;
        TIM3->CCR1 = (slot & 16u) ? width : 0;
    } else if (slot == TONE_SLOTS) {
        TIM3->CCR3 = TIM3->CCR1 = 0;
    } else {
        disable_output();
    }
}

/* 正常完成后常亮；故障后每四秒重复灯码，不自动恢复或重试。 */
static unsigned tone_fault_code(uint8_t flags) {
    if (flags & DRIVER)
        return 2;
    if (flags & ADC_BAD)
        return 4;
    if (flags & LOW_VIN)
        return 3;
    if (flags & RESET_FAULT)
        return 5;
    return 6;
}

static void tone_tick(uint32_t now) {
    if (trips) {
        uint32_t t = now % 4000u;
        if (t < 400u * tone_fault_code(trips) && (t % 400u) < 200u)
            GPIOB->BRR = LED2;
        else
            GPIOB->BSRR = LED2;
        return;
    }
    if (tone_width) {
        /* 使能后等 2 ms 再回读引脚。只能证明 MCU 端电平，不代表功率级导通。 */
        if (now - tone_started >= 2u && (GPIOB->IDR & EN) != EN_AC && tone_width)
            trip(TONE_BAD);
        return;
    }
    if (now - tone_wait_start < (tone_index ? 1000u : 2000u)) {
        GPIOB->BSRR = LED2;
        return;
    }
    if (tone_index == sizeof tone_widths / sizeof tone_widths[0]) {
        GPIOB->BRR = LED2;
        return;
    }
    /* 检查与置位在同一临界区，避免故障中断和重新使能交错。 */
    __disable_irq();
    if (!FAULT_HIGH)
        trips |= DRIVER;
    if ((GPIOB->IDR & EN) || (GPIOA->IDR & ((1u << 6) | (1u << 7))) || (GPIOB->IDR & 1u))
        trips |= TONE_BAD;
    if (!trips) {
        tone_started = tone_wait_start = ms;
        tone_slot = 0;
        tone_width = tone_widths[tone_index++];
        GPIOB->BSRR = (LED2 << 16) | ENABLE_AC;
    } else {
        disable_output();
    }
    __enable_irq();
}
#else
/* 只在此处打开使能。关中断内重新检查故障电平，避免中断停机后被主循环打开。 */
void sound(Note n, uint8_t level) {
    if (!level || !n.velocity || n.key < MIN_KEY || n.key > MAX_KEY) {
        silence();
        return;
    }
    /* 在主循环判别音源，中断只读取随音符一起提交的模式。 */
    bool builtin = p.state == LOCAL && !p.custom;
    /* 基础版上传曲和串口保留原降额；增强版仅在已有实测音域使用更高上限。 */
    uint32_t ceiling = n.key < 60 ? PEAK_TICKS / 2 : PEAK_TICKS;
    bool flat = builtin;
#ifdef PLAYER_ENHANCED
    if (!builtin && n.key >= 60) {
        /* D5～D6 靠近已试响音区；其余音高仍降额，G3～B3 保留原正弦调制与限制。 */
        ceiling = n.key >= 74 && n.key <= 86 ? MID_TICKS : 120u;
        flat = true;
    }
#endif
    uint32_t scaled = level * ceiling;
#ifdef PLAYER_HIGH_GAIN
    /* 新 20 档精确等于增强版的 100 档，整条音量曲线线性扩大 5 倍。
     * 内置曲与自定义曲均采用对应音区的原峰值为计算基准。 */
    if (builtin)
        ceiling = BIRTHDAY_TICKS;
    scaled = level * ceiling * 5u;
#ifdef PLAYER_HIGH_GAIN_HALF
    /* 新版 100 与原高增益 50 档等效，50 与原 25 档等效。
     * 计算仍保留原有音区比率，且各音区基准比较值均为偶数。 */
    scaled /= 2u;
#endif
#else
    if (builtin) {
        unsigned ticks = level <= 50u ? level * MID_TICKS / 50u : MID_TICKS + level - 50u;
        scaled = 100u * (ticks > BIRTHDAY_TICKS ? BIRTHDAY_TICKS : ticks);
    }
#endif
    /* 增益保留 8 位小数，低音量通过脉冲密度调节。 */
    DriveGain gain = (DriveGain)((scaled * n.velocity * 256u + 12699u) / 12700u);
    __disable_irq();
    if (!FAULT_HIGH)
        trips |= DRIVER;
    if (!trips) {
        step = melody_step[n.key - MIN_KEY];
        flat_drive = flat;
        peak = gain;
        remaining_samples = (uint32_t)n.ms * 32u;
#ifndef PLAYER_SELFTEST
        GPIOB->BSRR = ENABLE_AC;
#else
        GPIOB->BRR = EN;
#endif
    } else
        disable_output();
    __enable_irq();
}

/* 32 kHz DDS，四分之一正弦查表。相反半周交换 A、C 输出方向，B 相始终关闭。 */
void TIM3_IRQHandler(void) {
    TIM3->SR = 0;
    if (trips || !peak)
        return;
    if (!remaining_samples) {
        disable_output();
        return;
    }
    /* 每个音的末尾留 3 ms 收音，两个相同音高的音符也有清晰的分界。 */
    uint32_t target = peak;
    if (remaining_samples < 96)
        target = target * remaining_samples / 96;
    remaining_samples--;
    amplitude = (DriveGain)(target > amplitude + 128u ? amplitude + 128u : target);
    phase += step;
    unsigned x = phase >> 24;
    unsigned idx = (x & 64) ? 64 - (x & 63) : x & 63;
    /* 平顶波形增大半周内的有效脉冲面积，过零处保留斜坡。
     * 普通音源和增强版低音区仍使用正弦表。 */
    unsigned wave = quarter[idx];
    unsigned limit = PEAK_TICKS;
    if (flat_drive)
        wave = wave < 64u ? wave * 4u : 256u;
    bool use_gain_limit = flat_drive;
#ifdef PLAYER_HIGH_GAIN
    /* 正弦低音区同样使用各自的目标脉宽上限，避免原 48 tick 限制导致余量积累。 */
    use_gain_limit = true;
#endif
    if (use_gain_limit) {
        /* 量化余数不能把脉冲推过设定峰值；弱音仍满足 24 tick 的最小有效脉冲。 */
        limit = (peak + 255u) >> 8;
#ifdef PLAYER_HIGH_GAIN
        if (!flat_drive && limit < PEAK_TICKS)
            limit = PEAK_TICKS;
#endif
        if (limit < 24u)
            limit = 24u;
    }
    uint32_t width = pulse_width(wave, amplitude, &residual[x >> 7], limit);
#ifdef PLAYER_SELFTEST
    if (width)
        pulse_seen |= (x & 128) ? 2u : 1u;
#endif
    TIM3->CCR3 = (x & 128) ? 0 : width;
    TIM3->CCR1 = (x & 128) ? width : 0;
}
#endif

static void pin(GPIO_TypeDef *g, unsigned n, uint32_t mode) {
    volatile uint32_t *r = n < 8 ? &g->CRL : &g->CRH;
    unsigned shift = (n % 8) * 4;
    *r = (*r & ~(15u << shift)) | (mode << shift);
}

#ifndef PLAYER_SELFTEST
/* 在三相使能均为低、TIM3 尚未启动时配置。PA7 预置低再切推挽输出，
 * 并断开 CH2。只有 PB0 (A/CH3) 和 PA6 (C/CH1) 使用复用推挽。 */
static void configure_ac_outputs(void) {
    GPIOA->BRR = 1u << 7;
    pin(GPIOA, 7, 2);
    pin(GPIOA, 6, 10);
    pin(GPIOB, 0, 10);
    TIM3->CCR3 = TIM3->CCR2 = TIM3->CCR1 = 0;
    TIM3->CCER = TIM_CCER_CC3E | TIM_CCER_CC1E;
}
#endif

void USART1_IRQHandler(void) {
    uint32_t sr = USART1->SR;
    if (sr & (USART_SR_RXNE | 15u)) {
        uint8_t b = (uint8_t)USART1->DR;
        if (!(sr & 15) && ((wi + 1) & 511) != ri) {
            rx[wi] = b;
            wi = (wi + 1) & 511;
        }
    }
    if ((sr & USART_SR_TXE) && (USART1->CR1 & USART_CR1_TXEIE)) {
        if (tr == tw)
            USART1->CR1 &= ~USART_CR1_TXEIE;
        else {
            USART1->DR = tx[tr];
            tr = (tr + 1) & 127;
        }
    }
}

int uart_read(void) {
    if (ri == wi)
        return -1;
    int b = rx[ri];
    ri = (ri + 1) & 511;
    return b;
}

void uart_write(const uint8_t *data, unsigned n) {
    /* 整帧入队。主机未按一问一答发包导致队满时由主机重试，不阻塞播放节拍。 */
    if (n > ((tr - tw - 1u) & 127u))
        return;
    unsigned cursor = tw;
    while (n--) {
        tx[cursor] = *data++;
        cursor = (cursor + 1) & 127;
    }
    tw = cursor;
    USART1->CR1 |= USART_CR1_TXEIE;
}

static uint32_t sample(unsigned channel) {
    ADC1->SQR3 = channel;
    ADC1->CR2 |= ADC_CR2_SWSTART;
    uint32_t t = ms;
    while (!(ADC1->SR & ADC_SR_EOC))
        if (ms - t > 2) {
            trip(ADC_BAD);
            return 0;
        }
    return ADC1->DR;
}

void check_power(void) {
    /* R7/R8 等值，借助内部参考估算 VIN，避免假定 Vdda 始终等于 3300 mV。
     * 1200 为标称值，使用实测 VIN 校正。异常只锁停，不自动重启。 */
    uint32_t bat = 0, ref = 0;
    for (int i = 0; i < 4; i++) {
        bat += sample(0);
        ref += sample(17);
    }
    if (ref < 4000 || ref > 8000) {
        trip(ADC_BAD);
#if !defined(PLAYER_SELFTEST) && !defined(PLAYER_TONETEST)
        voltage_warning_sample(0, ms, false);
#endif
        return;
    }
    millivolts = (uint16_t)((bat * 2400u + ref / 2) / ref);
#if !defined(PLAYER_SELFTEST) && !defined(PLAYER_TONETEST)
    voltage_warning_sample(millivolts, ms, !(trips & ADC_BAD));
#endif
    if (millivolts < VIN_MIN_MV || millivolts > 4500)
        trip(LOW_VIN);
    if (!FAULT_HIGH)
        trip(DRIVER);
}

const uint8_t *flash_ptr(uint32_t a) {
    return (const uint8_t *)a;
}

static bool prepare(uint32_t a, unsigned bytes) {
    if (a < 0x08005000u || a >= 0x08008000u || bytes > 0x08008000u - a || (a | bytes) & 1u)
        return false;
    check_power();
    if (trips || millivolts < 3550)
        return false;
    if (FLASH->CR & FLASH_CR_LOCK) {
        FLASH->KEYR = 0x45670123u;
        FLASH->KEYR = 0xcdef89abu;
    }
    FLASH->SR = FLASH_SR_EOP | FLASH_SR_PGERR | FLASH_SR_WRPRTERR;
    return !(FLASH->CR & FLASH_CR_LOCK);
}

static bool ready(void) {
    while (FLASH->SR & FLASH_SR_BSY) {
    }
    return !(FLASH->SR & (FLASH_SR_PGERR | FLASH_SR_WRPRTERR)) && !trips;
}

bool erase_page(uint32_t a) {
    if ((a & 1023) || !prepare(a, 1024))
        return false;
    FLASH->CR = FLASH_CR_PER;
    FLASH->AR = a;
    FLASH->CR |= FLASH_CR_STRT;
    bool ok = ready();
    FLASH->CR = FLASH_CR_LOCK;
    return ok;
}

bool flash_write(uint32_t a, const void *src, unsigned bytes) {
    if (!prepare(a, bytes))
        return false;
    const uint8_t *v = src;
    bool ok = true;
    FLASH->CR = FLASH_CR_PG;
    for (unsigned i = 0; i < bytes && ok; i += 2) {
        volatile uint16_t *dst = (volatile uint16_t *)(a + i);
        *dst = get16(v + i);
        ok = ready() && *dst == get16(v + i);
    }
    FLASH->CR = FLASH_CR_LOCK;
    return ok;
}

#ifdef PLAYER_SELFTEST
/* PB5 通过 LED2 和 R11 接 3.3 V，输出低时点亮。
 * 三个 PWM 脚在自检中保持普通推挽低电平，定时器通道也不接到引脚。 */
static void diagnostic_pins(void) {
    GPIOA->BRR = (1u << 6) | (1u << 7);
    GPIOB->BRR = EN | 1u;
    pin(GPIOA, 6, 2);
    pin(GPIOA, 7, 2);
    pin(GPIOB, 0, 2);
    GPIOB->BSRR = LED2;
    pin(GPIOB, 5, 2);
    TIM3->CCER = 0;
}

/* 优先显示故障。一次通过只表示本窗口内软件生成了两种极性。
 * 休止段过长、静音、定时结束或中断未执行都可能返回 6。 */
static unsigned diagnostic_code(uint8_t flags, unsigned seen) {
    if (flags & DRIVER)
        return 2;
    if (flags & ADC_BAD)
        return 4;
    if (flags & LOW_VIN)
        return 3;
    if (flags & RESET_FAULT)
        return 5;
    return (!flags && seen == 3) ? 1 : 6;
}

static void diagnostic_tick(uint32_t now) {
    static uint32_t group_start;
    static unsigned code;
    /* 开机先采样一秒，此后每四秒一组。同组中途不改闪烁次数。 */
    if (now - group_start >= (code ? 4000u : 1000u)) {
        group_start = now;
        __disable_irq();
        code = diagnostic_code(trips, pulse_seen);
        pulse_seen = 0;
        __enable_irq();
    }
    uint32_t t = now - group_start;
    if (t < code * 400u && (t % 400u) < 200u)
        GPIOB->BRR = LED2;
    else
        GPIOB->BSRR = LED2;
}
#endif

static void setup(void) {
    RCC->APB2ENR |= RCC_APB2ENR_IOPAEN | RCC_APB2ENR_IOPBEN | RCC_APB2ENR_AFIOEN | RCC_APB2ENR_USART1EN |
                    RCC_APB2ENR_ADC1EN;
    RCC->APB1ENR |= RCC_APB1ENR_TIM3EN;
    GPIOB->BRR = EN;
    for (unsigned i = 12; i <= 14; i++)
        pin(GPIOB, i, 2);
    pin(GPIOB, 1, 4);
    pin(GPIOA, 0, 0);
#ifdef PLAYER_SELFTEST
    diagnostic_pins();
#elif defined(PLAYER_TONETEST)
    GPIOB->BSRR = LED2;
    pin(GPIOB, 5, 2);
#else
    GPIOB->BSRR = LED2;
    pin(GPIOB, 5, 2);
    pin(GPIOA, 9, 11);
    pin(GPIOA, 10, 4);
#endif
    if (RCC->CSR & (RCC_CSR_IWDGRSTF | RCC_CSR_WWDGRSTF))
        trips |= RESET_FAULT;
    RCC->CSR |= RCC_CSR_RMVF;
    SysTick_Config(64000);
    NVIC_SetPriority(SysTick_IRQn, 2);
    IWDG->KR = 0x5555;
    IWDG->PR = 3;
    IWDG->RLR = 1250;
    IWDG->KR = 0xcccc;
    IWDG->KR = 0xaaaa;
#if !defined(PLAYER_SELFTEST) && !defined(PLAYER_TONETEST)
    USART1->BRR = 556;
    USART1->CR1 = USART_CR1_UE | USART_CR1_TE | USART_CR1_RE | USART_CR1_RXNEIE;
    NVIC_SetPriority(USART1_IRQn, 3);
    NVIC_EnableIRQ(USART1_IRQn);
#endif
    TIM3->ARR = 1999;
    /* CH1、CH3 为 PWM 模式 1，启用预装载；CH2 不输出。 */
    TIM3->CCMR1 = 0x68;
    TIM3->CCMR2 = 0x68;
#ifndef PLAYER_SELFTEST
    configure_ac_outputs();
#endif
    TIM3->EGR = 1;
    TIM3->DIER = 1;
    NVIC_SetPriority(TIM3_IRQn, 1);
    NVIC_EnableIRQ(TIM3_IRQn);
    TIM3->CR1 = TIM_CR1_CEN | TIM_CR1_ARPE;
    ADC1->SMPR2 = 7;
    ADC1->SMPR1 = 7u << 21;
    ADC1->CR2 = ADC_CR2_TSVREFE | ADC_CR2_ADON | ADC_CR2_EXTTRIG | (7u << 17);
    while (ms < 10) {
    }
    ADC1->CR2 |= ADC_CR2_RSTCAL;
    while (ADC1->CR2 & ADC_CR2_RSTCAL) {
    }
    ADC1->CR2 |= ADC_CR2_CAL;
    while (ADC1->CR2 & ADC_CR2_CAL) {
    }
    AFIO->EXTICR[0] = 1u << 4;
    EXTI->FTSR |= 2;
    EXTI->PR = 2;
    EXTI->IMR |= 2;
    NVIC_SetPriority(EXTI1_IRQn, 0);
    NVIC_EnableIRQ(EXTI1_IRQn);
    check_power();
}

int main(void) {
    setup();
#ifdef PLAYER_TONETEST
    tone_wait_start = ms;
    uint32_t last = ms;
    for (;;) {
        if (!FAULT_HIGH && !trips)
            trip(DRIVER);
        if (ms - last >= 5u) {
            last = ms;
            check_power();
        }
        tone_tick(ms);
        IWDG->KR = 0xaaaa;
    }
#else
    start_player();
    uint32_t last = ms;
    for (;;) {
        if (!FAULT_HIGH && !trips)
            trip(DRIVER);
        if (ms - last >= 5u) {
            last = ms;
            check_power();
        }
        advance();
#ifdef PLAYER_SELFTEST
        diagnostic_tick(ms);
#else
        poll_uart();
        voltage_warning_tick(ms);
#endif
        IWDG->KR = 0xaaaa;
    }
#endif
}
