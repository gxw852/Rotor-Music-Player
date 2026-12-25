/* 用内存模拟 TIM3、GPIOB 和 EXTI，执行原固件的发音与故障中断。
 * 仅校验比较值与指令序列，不模拟 SS6343M 实际延时、绕组电流或机械运动。 */
#include <stdio.h>
#include <stdint.h>
#include <assert.h>
#include <math.h>
#include <stdlib.h>
#define __CORE_CM3_H_GENERIC
#define __CORE_CM3_H_DEPENDANT
#define __IO volatile
#define STM32F103x6
#include "stm32f1xx.h"
#undef TIM3
#undef GPIOA
#undef GPIOB
#undef EXTI
static TIM_TypeDef tim;
static GPIO_TypeDef gpio;
static GPIO_TypeDef gpio_a;
#define GPIOA (&gpio_a)
static EXTI_TypeDef ext;

static struct {
    unsigned VTOR;
} core;

#define TIM3 (&tim)
#define GPIOB (&gpio)
#define EXTI (&ext)
#define SCB (&core)
#define __get_PRIMASK() (0u)
#define __set_PRIMASK(x) ((void)(x))
#define __disable_irq() ((void)0)
#define __enable_irq() ((void)0)
#define NVIC_SetPriority(x, y) ((void)0)
#define NVIC_EnableIRQ(x) ((void)0)
#define SysTick_Config(t) ((void)0)
#define main target_entry
#include "../firmware/Drivers/board.c"
#undef main

#ifndef PLAYER_SELFTEST
/* 使用独立的引脚和位值检查实际配置，避免固件和测试一起选错通道。 */
static void check_ac_outputs(void) {
    tim.CCER = 0x111;
    tim.CCR1 = tim.CCR2 = tim.CCR3 = 99;
    configure_ac_outputs();
    assert((gpio_a.CRL >> 24) == 0x2a && gpio_a.BRR == (1u << 7));
    assert((gpio.CRL & 15u) == 10 && tim.CCER == 0x101);
    assert(!tim.CCR1 && !tim.CCR2 && !tim.CCR3);
}
#endif
