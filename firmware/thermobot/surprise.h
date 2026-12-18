/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#ifndef THERMOBOT_SURPRISE_H
#define THERMOBOT_SURPRISE_H
#include "experience.h"
/* Small action-conditioned temperature predictor. Mean absolute residual
 * is learned before any later sample is scored. A large jump is ambiguous:
 * do not assert that the external world changed. */
struct surprise_memory {
    unsigned int scored,shocks,softened,fast_updates,boost,skipped,peak_error;
    short mean[TD_ACTIONS];
    unsigned char spread[TD_ACTIONS],count[TD_ACTIONS];
};
static inline int surprise_abs(int x){return x<0?-x:x;}
static inline void surprise_reset(volatile struct surprise_memory *m){
    m->scored=m->shocks=m->softened=m->fast_updates=m->boost=m->skipped=m->peak_error=0;
    for(unsigned int a=0;a<TD_ACTIONS;a++){m->mean[a]=0;m->spread[a]=0;m->count[a]=0;}
}
/* Returns 1 on an anomalous temperature transition. Q4 mean; spread in ADC
 * counts. Absolute jump >=24 ADC counts is suspicious even during cold start.
 * With >=4 samples, residual >=12 counts and >4*spread+4 also qualifies.
 * Ignore the exceptional transition for both predictor and Q-learning. */
static inline unsigned int surprise_observe(volatile struct surprise_memory *m,
    unsigned int action,int delta){
    int q4=delta*16,old=m->mean[action],err=surprise_abs(q4-old);
    unsigned int e=(unsigned int)(err+15)/16u,n=m->count[action];
    if(n>=4){m->scored++;if(e>m->peak_error)m->peak_error=e;}
    if(surprise_abs(delta)>=24||(n>=4&&e>=12&&e>4u*m->spread[action]+4u)){
        m->shocks++;m->skipped++;m->boost=24;return 1;
    }
    if(n==0){m->mean[action]=(short)q4;m->spread[action]=0;}
    else{
        int d=(q4-old)/4;
        if(!d&&q4!=old)d=q4>old?1:-1;
        m->mean[action]=(short)(old+d);
        int target=e>255?255:(int)e;
        int spread=m->spread[action],step=(target-spread)/4;
        if(!step&&target!=spread)step=target>spread?1:-1;
        m->spread[action]=(unsigned char)(spread+step);
    }
    if(n<255)m->count[action]++;
    return 0;
}
/* Soften only the previous and current state rows. Preserve visits and
 * all other rows. This discounts confidence, not proof of obsolete knowledge. */
static inline void surprise_soften(volatile struct surprise_memory *s,
    volatile struct avoid_memory *m,unsigned int before,unsigned int after){
    for(unsigned int a=0;a<TD_ACTIONS;a++){
        if(m->visited[before]&(1u<<a)){m->q[before][a]/=2;s->softened++;}
        if(after!=before&&(m->visited[after]&(1u<<a))){m->q[after][a]/=2;s->softened++;}
    }
}
#endif
