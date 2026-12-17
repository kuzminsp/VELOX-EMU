/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#ifndef THERMOBOT_CONTEXT_H
#define THERMOBOT_CONTEXT_H
#include "policy.h"
/* Temperature trend (falling, stable, rising) x front range (near, far).
 * This is a local sensor history, not heading or a map. */
#define CONTEXTS 6u
#define ACTIONS 16u
struct context_cell {short sum;unsigned short count;};
struct context_memory {
    unsigned int samples,occupied,scored,error_context_q4,error_global_q4;
    unsigned int context_used,last_context,last_selected;
    struct context_cell bins[CONTEXTS][ACTIONS];
};
static inline unsigned int context_index(int delta,unsigned int range){
    unsigned int trend=delta<0?0u:delta>0?2u:1u;
    return (trend<<1)|(range>=128u);
}
static inline void context_reset(volatile struct context_memory *m){
    m->samples=0;m->occupied=0;m->scored=0;m->error_context_q4=0;
    m->error_global_q4=0;m->context_used=0;m->last_context=0;m->last_selected=0;
    for(unsigned int i=0;i<CONTEXTS;i++)
        for(unsigned int j=0;j<ACTIONS;j++){m->bins[i][j].sum=0;m->bins[i][j].count=0;}
}
static inline void context_observe(volatile struct context_memory *m,unsigned int ctx,
    unsigned int action,int delta){
    volatile struct context_cell *c=&m->bins[ctx][action];
    if(c->count==0)m->occupied++;
    // 31*1023 fits signed 16-bit; halve before adding the 32nd sample.
    if(c->count>=31){c->sum=(short)(c->sum/2);c->count>>=1;}
    c->sum=(short)((int)c->sum+delta);c->count++;
    m->samples++;
}
/* Q4 mean retains sub-ADC changes that integer division previously discarded.
 * |sum| <= 255*1023, so shifted numerator needs at most 22 bits. */
static inline int mean_q4(int sum,unsigned int n){
    if(!n)return 0;
    unsigned int x=(sum<0?(unsigned int)(-sum):(unsigned int)sum)<<4,q=0;
    for(int bit=21;bit>=0;bit--){
        if((x>>bit)>=n){x-=n<<bit;q|=1u<<bit;}
    }
    return sum<0?-(int)q:(int)q;
}
static inline unsigned int context_forecasts(const volatile struct sensor_memory *global,
    const volatile struct context_memory *m,unsigned int ctx,unsigned int action,
    int *global_q4,int *context_q4){
    const volatile struct association *a=&global->bins[action];
    const volatile struct context_cell *b=&m->bins[ctx][action];
    *global_q4=mean_q4(a->sum0,a->count);
    *context_q4=mean_q4(b->sum,b->count);
    return b->count>=2&&a->count>=2;
}
static inline void context_score(volatile struct context_memory *m,
    unsigned int supported,int global_q4,int context_q4,int delta){
    if(!supported)return;
    int actual=delta*16;
    m->error_context_q4+=magnitude(actual-context_q4);
    m->error_global_q4+=magnitude(actual-global_q4);
    m->scored++;
}
static inline int deficit_q4(int adc){
    return adc<471*16?471*16-adc:adc>511*16?adc-511*16:0;
}
/* mode 0=random, 1=global mean, 2=contextual with global fallback.
 * Both learners use identical Q4 arithmetic, actions and exploration rate. */
static inline struct choice context_choose(const volatile struct sensor_memory *global,
    const volatile struct context_memory *m,unsigned int ctx,unsigned int temperature,
    unsigned int rng,unsigned int mode){
    struct choice c;
    c.proposed=16;c.selected=rng&15u;c.kind=0;c.score=-32768;
    int now=(int)temperature*16,current=deficit_q4(now);
    for(unsigned int i=0;i<16;i++){
        unsigned int action=(i+((rng>>8)&15u))&15u;
        if(global->bins[action].count<2)continue;
        int global_q4,context_q4;
        unsigned int supported=context_forecasts(global,m,ctx,action,&global_q4,&context_q4);
        int estimated=now+((mode!=1&&supported)?context_q4:global_q4);
        if(estimated<0)estimated=0;
        if(estimated>1023*16)estimated=1023*16;
        int score=current-deficit_q4(estimated)-
            (int)((motor_level(action&3u)+motor_level(action>>2))>>2);
        if(c.proposed==16||score>c.score){c.proposed=action;c.score=score;}
    }
    if(mode){
        if(c.proposed==16)c.kind=3;
        else if(((rng>>16)&3u)==0)c.kind=1;
        else{c.kind=2;c.selected=c.proposed;}
    }
    return c;
}
#endif
