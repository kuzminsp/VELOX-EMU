/* SPDX-License-Identifier: MIT OR Apache-2.0 */
typedef unsigned int u32;
#define MMIO(a) (*(volatile u32 *)(a))
#ifndef SPONTANEOUS
#define SPONTANEOUS 0
#endif
#ifndef ASSOCIATIVE
#define ASSOCIATIVE 0
#endif
#ifndef PREDICTIVE
#define PREDICTIVE 0
#endif
#ifndef POLICY
#define POLICY 0
#endif
#ifndef ADAPTIVE
#define ADAPTIVE 0
#endif
#ifndef CONTEXTUAL
#define CONTEXTUAL 0
#endif
#ifndef CONTEXT_MODE
#define CONTEXT_MODE 0
#endif
#ifndef TD
#define TD 0
#endif
#ifndef TD_MODE
#define TD_MODE 0
#endif
#ifndef AVOID
#define AVOID 0
#endif
#ifndef AVOID_MODE
#define AVOID_MODE 0
#endif
#ifndef LIFE
#define LIFE 0
#endif
#ifndef SURPRISE
#define SURPRISE 0
#endif
 #ifndef PACED
#define PACED 0
#endif
#ifndef TRACE_LEARN
#define TRACE_LEARN 0
#endif
 #ifndef BODY_MODEL
#define BODY_MODEL 0
#endif
#ifndef BODY_USE
#define BODY_USE 0
#endif
#ifndef TRUST_MODEL
#define TRUST_MODEL 0
#endif
#ifndef TRUST_MODE
#define TRUST_MODE 0
#endif
#ifndef PLAN_MODEL
#define PLAN_MODEL 0
#endif
#ifndef PLAN_USE
#define PLAN_USE 0
#endif
#if PLAN_MODEL
#include "plan.h"
#endif
#if TRUST_MODEL
#include "trust.h"
#endif
#if BODY_MODEL
#include "body.h"
#endif
#if TRACE_LEARN
#include "trace.h"
#endif
#if SURPRISE
#include "surprise.h"
#endif
#if ASSOCIATIVE
#include "memory.h"
#endif
#if PREDICTIVE
#include "prediction.h"
#endif
#if POLICY
#include "policy.h"
#endif
#if CONTEXTUAL
#include "context.h"
#endif
#if TD
#include "td.h"
#endif
#if AVOID
#include "avoid.h"
#endif
#if LIFE
#include "experience.h"
#endif
struct observation {u32 magic,version,mode,epochs,input0,input1,comfort,output0,output1,rng;};
__attribute__((section(".observation"))) volatile struct observation obs;
#if ASSOCIATIVE
__attribute__((section(".association"))) volatile struct sensor_memory memory;
#endif
#if PREDICTIVE
__attribute__((section(".prediction"))) volatile struct prediction_report prediction;
#endif
#if POLICY
#if AVOID
__attribute__((section(".avoid_policy"))) volatile struct policy_report policy;
#else
__attribute__((section(".policy"))) volatile struct policy_report policy;
#endif
#endif
#if CONTEXTUAL
__attribute__((section(".context"))) volatile struct context_memory context;
#endif
#if TD
__attribute__((section(".td"))) volatile struct td_memory td;
#endif
#if AVOID
__attribute__((section(".avoid_memory"))) volatile struct avoid_memory avoid;
#endif
#if LIFE
__attribute__((section(".experience_report"))) volatile struct experience_report experience;
#endif
#if SURPRISE
__attribute__((section(".surprise"))) volatile struct surprise_memory surprise;
#endif
#if TRACE_LEARN
__attribute__((section(".trace_memory"))) volatile struct trace_memory trace;
#endif
#if BODY_MODEL
__attribute__((section(".body_memory"))) volatile struct body_memory body;
#endif
#if TRUST_MODEL
__attribute__((section(".trust_memory"))) volatile struct trust_memory trust;
#endif
#if PLAN_MODEL
__attribute__((section(".plan_memory"))) volatile struct plan_memory plan;
#endif
static u32 random_word(u32 x){x^=x<<13;x^=x>>17;x^=x<<5;return x;}
static u32 sample(u32 channel){
    MMIO(0x40012434)=channel;
    MMIO(0x40012408)=0x00400001;
    return MMIO(0x4001244c)&1023u;
}
static u32 comfort(u32 x){
    u32 deficit=x<471u?471u-x:x>511u?x-511u:0u;
    return deficit>=200u?0u:1000u-((deficit<<2)+deficit);
}
#if PACED
/* TIM2 free-running 16-bit counter. Polling GPIO PWM, not alternate-function
 * hardware PWM. Reserve a fixed computation window with motors off. */
#define TIM2_CNT MMIO(0x40000024)
static void wait_until(u32 deadline){
    while(((TIM2_CNT-deadline)&0xffffu)>=0x8000u){}
}
static void emit_paced(u32 a,u32 b,u32 start){
    u32 base=(start+4096u)&0xffffu;
    for(u32 frame=0;frame<32u;frame++){
        wait_until(base);
        u32 pins=(a?2u:0u)|(b?16u:0u);
        MMIO(0x40011010)=pins;
        if(a<=b){
            if(a){wait_until((base+(a<<5))&0xffffu);MMIO(0x40011014)=2u;}
            if(b){wait_until((base+(b<<5))&0xffffu);MMIO(0x40011014)=16u;}
        }else{
            if(b){wait_until((base+(b<<5))&0xffffu);MMIO(0x40011014)=16u;}
            if(a){wait_until((base+(a<<5))&0xffffu);MMIO(0x40011014)=2u;}
        }
        base=(base+512u)&0xffffu;
    }
    wait_until(base);
}
#else
static void emit(u32 a,u32 b){
    for(u32 frame=0;frame<32u;frame++)
        for(u32 phase=0;phase<16u;phase++){
            u32 pins=(phase<a?2u:0u)|(phase<b?16u:0u);
            MMIO(0x40011010)=pins;
            MMIO(0x40011014)=18u^pins;
        }
}
#endif
void main(void){
    MMIO(0x40021018)|=0x210u;
    MMIO(0x40011000)=(MMIO(0x40011000)&~0x000f00f0u)|0x00030030u;
    MMIO(0x40011014)=18u;
    obs.magic=0x54424f54u;obs.version=LIFE?8:AVOID?7:TD?6:CONTEXTUAL?5:POLICY?4:PREDICTIVE?3:ASSOCIATIVE?2:1;obs.mode=PLAN_MODEL?(23+PLAN_USE):TRUST_MODEL?(20+TRUST_MODE):BODY_MODEL?(18+BODY_USE):TRACE_LEARN?17:SURPRISE?16:LIFE?15:AVOID?(12+AVOID_MODE):TD?(9+TD_MODE):CONTEXTUAL?(6+CONTEXT_MODE):POLICY?(4+ADAPTIVE):PREDICTIVE?3:ASSOCIATIVE?2:SPONTANEOUS;
    obs.epochs=0;obs.rng=0x12345678u;obs.output0=0;obs.output1=0;
#if ASSOCIATIVE
    memory_reset(&memory);
    u32 previous0=0,previous1=0,previous_comfort=0;
#endif
    #if PREDICTIVE
    prediction_reset(&prediction);
    int predicted[3]={0,0,0};u32 known=0;
    #endif
#if POLICY
    policy_reset(&policy);
#endif
#if CONTEXTUAL
    context_reset(&context);
    u32 preceding_context=0,preceding_action=0,supported=0;
    int global_q4=0,context_q4=0;
#endif
#if TD
    td_reset(&td);
    u32 previous_state=0,previous_action=0;
#endif
#if AVOID
    avoid_reset(&avoid);
    u32 avoid_previous0=0,avoid_previous1=0,avoid_previous_state=0,avoid_previous_action=0;
#endif
#if LIFE
    experience_reset(&experience);
    experience_load(&avoid,&experience,(const volatile struct experience_blob*)0x00003c00u);
#endif
#if SURPRISE
    surprise_reset(&surprise);
#endif
#if TRACE_LEARN
    trace_reset(&trace);
#endif
#if BODY_MODEL
    body_reset(&body);
#endif
#if TRUST_MODEL
    trust_reset(&trust);
#endif
#if PLAN_MODEL
    plan_reset(&plan);
#endif
#if PACED
    MMIO(0x4002101c)|=1u;
    MMIO(0x40000000)=0;
    MMIO(0x40000028)=0;
    MMIO(0x4000002c)=65535;
    MMIO(0x40000014)=1;
    MMIO(0x40000000)=1;
    u32 epoch_start=TIM2_CNT;
#endif
    for(;;){
        u32 current0=sample(0),current1=sample(1),current_comfort=comfort(current0);
#if CONTEXTUAL
        int delta=obs.epochs?(int)current0-(int)previous0:0;
        if(obs.epochs){
            context_score(&context,supported,global_q4,context_q4,delta);
            context_observe(&context,preceding_context,preceding_action,delta);
        }
        u32 current_context=context_index(delta,current1);
#endif
#if TD
        int td_delta=obs.epochs?(int)current0-(int)previous0:0;
        u32 state=td_state(current0,td_delta);
        if(obs.epochs)td_update(&td,previous_state,previous_action,state,
            td_reward(previous0,current0),obs.mode!=10);
#endif
#if AVOID
        int avoid_delta=obs.epochs?(int)current0-(int)avoid_previous0:0;
        u32 state=avoid_state(current0,avoid_delta,current1);
#if SURPRISE
 #if BODY_MODEL
 #if TRUST_MODEL
        if(obs.epochs)trust_observe(&trust,&body,&surprise,avoid_previous_action,avoid_delta,(int)current1-(int)avoid_previous1);
#endif
        if(obs.epochs)body_observe(&body,&surprise,avoid_previous_action,avoid_delta,(int)current1-(int)avoid_previous1);
#endif
        u32 shock=obs.epochs?surprise_observe(&surprise,avoid_previous_action,avoid_delta):0;
        if(shock)surprise_soften(&surprise,&avoid,avoid_previous_state,state);
#if TRACE_LEARN
        if(shock)trace_clear(&trace);
#endif
        if(obs.epochs&&!shock){
            if(surprise.boost)surprise.fast_updates++;
#if TRACE_LEARN
            trace_update(&trace,&avoid,avoid_previous_state,avoid_previous_action,state,
                td_reward(avoid_previous0,current0),proximity_reward(avoid_previous1,current1),
                current1<AVOID_NEAR,surprise.boost!=0);
#else
            avoid_update_rate(&avoid,avoid_previous_state,avoid_previous_action,state,
                td_reward(avoid_previous0,current0),proximity_reward(avoid_previous1,current1),
                current1<AVOID_NEAR,1,surprise.boost?2:4);
#endif
        }
#else
        if(obs.epochs)avoid_update(&avoid,avoid_previous_state,avoid_previous_action,state,
            td_reward(avoid_previous0,current0),proximity_reward(avoid_previous1,current1),
            current1<AVOID_NEAR,obs.mode!=13);
#endif
#if LIFE
        u32 exploration_mask=experience_rate(&experience,current0,current1,avoid.last_reward,obs.epochs!=0);
#if SURPRISE
        if(surprise.boost){exploration_mask=1;surprise.boost--;}
#endif
#endif
        avoid_previous0=current0;avoid_previous1=current1;
#endif
#if ASSOCIATIVE
        // Outputs still describe the preceding interval. Observe before choosing new ones.
#if PREDICTIVE
        // Score the forecast made before emit(), before learning this outcome.
        if(obs.epochs)prediction_score(&prediction,known,predicted,
            (int)current0-(int)previous0,(int)current1-(int)previous1,
            (int)current_comfort-(int)previous_comfort);
#endif
        if(obs.epochs)memory_observe(&memory,obs.output0,obs.output1,
            (int)current0-(int)previous0,(int)current1-(int)previous1,
            (int)current_comfort-(int)previous_comfort);
        previous0=current0;previous1=current1;previous_comfort=current_comfort;
#endif
        obs.input0=current0;obs.input1=current1;obs.comfort=current_comfort;
#if SPONTANEOUS
        obs.rng=random_word(obs.rng);
#if POLICY
        // Both control and adaptive images compute the same candidates.
        // Only adaptive mode is allowed to act on the learned prediction.
#if AVOID
#if LIFE
#if BODY_MODEL
#if TRUST_MODEL
#if PLAN_MODEL
        struct choice chosen=plan_choose(&plan,&trust,&body,&surprise,&avoid,state,current0,current1,obs.rng,exploration_mask,PLAN_USE);
#else
        struct choice chosen=trust_choose(&trust,&body,&surprise,&avoid,state,current0,current1,obs.rng,exploration_mask,TRUST_MODE);
#endif
#else
        struct choice chosen=body_choose(&body,&surprise,&avoid,state,current0,current1,obs.rng,exploration_mask,BODY_USE);
#endif
#else
        struct choice chosen=avoid_choose_rate(&avoid,state,obs.rng,1,exploration_mask);
#endif
#else
        struct choice chosen=avoid_choose(&avoid,state,obs.rng,obs.mode!=12);
#endif
 #if TRACE_LEARN
        if(chosen.kind!=2)trace_clear(&trace);
#endif
        avoid_previous_state=state;avoid_previous_action=chosen.selected;
        avoid.last_state=state;avoid.last_action=chosen.selected;
#elif TD
        struct choice chosen=td_choose(&td,state,obs.rng,obs.mode!=9);
        previous_state=state;previous_action=chosen.selected;
        td.last_state=state;td.last_action=chosen.selected;
#elif CONTEXTUAL
        struct choice chosen=context_choose(&memory,&context,current_context,current0,obs.rng,obs.mode-6u);
        preceding_context=current_context;preceding_action=chosen.selected;
        supported=context_forecasts(&memory,&context,current_context,chosen.selected,&global_q4,&context_q4);
        if(obs.mode==8&&chosen.kind==2&&supported)context.context_used++;
        context.last_context=current_context;context.last_selected=chosen.selected;
#else
        struct choice chosen=choose_action(&memory,current0,obs.rng,obs.mode==5);
#endif
        policy_record(&policy,chosen);
        obs.output0=motor_level(chosen.selected&3u);
        obs.output1=motor_level(chosen.selected>>2);
#else
        obs.output0=obs.rng&15u;obs.output1=(obs.rng>>8)&15u;
#endif
#endif
#if PREDICTIVE
        known=predict(&memory,obs.output0,obs.output1,predicted);
#endif
#if PACED
        emit_paced(obs.output0,obs.output1,epoch_start);
        epoch_start=(epoch_start+20480u)&0xffffu;
#else
        emit(obs.output0,obs.output1);
#endif
        obs.epochs++;
    }
}
