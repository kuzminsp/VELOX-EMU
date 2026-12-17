/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#ifndef THERMOBOT_POLICY_H
#define THERMOBOT_POLICY_H
#include "prediction.h"
/* The action space contains all 16 pairs of four motor levels.
 * These numbers have no semantic direction labels in the guest. */
static inline unsigned int motor_level(unsigned int bin){return bin+(bin<<2);}
static inline int thermal_deficit(int adc){
    return adc<471?471-adc:adc>511?adc-511:0;
}
struct choice {unsigned int proposed,selected,kind;int score;};
/* A candidate is scored using its predicted temperature change, not the
 * marginal comfort change learnt on a different side of the comfort band.
 * Weak effort penalty resolves small differences; it is an innate cost.
 * Require two observations. Tie order is seeded to avoid fixed-index bias. */
static inline struct choice choose_action(const volatile struct sensor_memory *m,
    unsigned int temperature,unsigned int rng,unsigned int adaptive){
    struct choice c;
    c.proposed=16;c.selected=rng&15u;c.kind=0;c.score=-32768;
    int current=thermal_deficit((int)temperature);
    for(unsigned int i=0;i<16;i++){
        unsigned int index=(i+((rng>>8)&15u))&15u;
        const volatile struct association *cell=&m->bins[index];
        unsigned int count=cell->count;
        if(count<2)continue;
        int forecast=(int)temperature+signed_mean(cell->sum0,count);
        if(forecast<0)forecast=0;
        if(forecast>1023)forecast=1023;
        int score=(current-thermal_deficit(forecast))*16-
            (int)((motor_level(index&3u)+motor_level(index>>2))>>2);
        if(c.proposed==16||score>c.score){c.proposed=index;c.score=score;}
    }
    if(adaptive){
        if(c.proposed==16)c.kind=3;                 // cold fallback
        else if(((rng>>16)&3u)==0)c.kind=1;          // 25% exploration
        else {c.kind=2;c.selected=c.proposed;}       // exploitation
    }
    return c;
}
struct policy_stats {
    unsigned int steps,random,explore,exploit,fallback,proposed,selected;
    int score;
};
struct policy_report {unsigned int active;struct policy_stats slot[2];};
static inline void policy_reset(volatile struct policy_report *r){
    r->active=0;
    for(unsigned int i=0;i<2;i++){
        volatile struct policy_stats *s=&r->slot[i];
        s->steps=0;s->random=0;s->explore=0;s->exploit=0;s->fallback=0;
        s->proposed=16;s->selected=0;s->score=0;
    }
}
static inline void policy_record(volatile struct policy_report *r,struct choice c){
    unsigned int a=r->active,b=a^1u;
    const volatile struct policy_stats *old=&r->slot[a];
    volatile struct policy_stats *next=&r->slot[b];
    next->steps=old->steps+1;
    next->random=old->random+(c.kind==0);
    next->explore=old->explore+(c.kind==1);
    next->exploit=old->exploit+(c.kind==2);
    next->fallback=old->fallback+(c.kind==3);
    next->proposed=c.proposed;next->selected=c.selected;next->score=c.score;
    r->active=b;
}
#endif
