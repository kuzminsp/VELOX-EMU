/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#ifndef THERMOBOT_BODY_H
#define THERMOBOT_BODY_H
#include "surprise.h"
/* Temperature model is already in surprise_memory. Add range delta model,
 * action-conditioned, marginal over pose. Predictions are scored before
 * the observed sample changes either model. No geometry or motor labels. */
struct body_memory {
    unsigned int scored,error_temp,error_range,baseline_temp,baseline_range;
    unsigned int candidates,used,changed,rejected;
    short range_mean[TD_ACTIONS];
    unsigned char range_spread[TD_ACTIONS],range_count[TD_ACTIONS];
};
static inline void body_reset(volatile struct body_memory *b){
    b->scored=b->error_temp=b->error_range=b->baseline_temp=b->baseline_range=0;
    b->candidates=b->used=b->changed=b->rejected=0;
    for(unsigned int a=0;a<TD_ACTIONS;a++){
        b->range_mean[a]=0;b->range_spread[a]=0;b->range_count[a]=0;
    }
}
static inline int body_clamp_adc(int n){return n<0?0:n>1023?1023:n;}
static inline int body_abs(int n){return n<0?-n:n;}
static inline int body_move_quarter(int old,int target){
    int step=(target-old)/4;
    if(!step&&target!=old)step=target>old?1:-1;
    return old+step;
}
/* Call before surprise_observe mutates the temperature predictor.
 * The exceptional transition can be scored but is excluded from fitting. */
static inline void body_observe(volatile struct body_memory *b,
    const volatile struct surprise_memory *t,unsigned int a,int dt,int dr){
    int target=dr*16,old=b->range_mean[a],err=body_abs(target-old);
    unsigned int n=b->range_count[a];
    if(n>=4&&t->count[a]>=4){
        b->scored++;
        b->error_temp+=(unsigned int)body_abs(dt*16-t->mean[a]);
        b->error_range+=(unsigned int)err;
        b->baseline_temp+=(unsigned int)body_abs(dt*16);
        b->baseline_range+=(unsigned int)body_abs(target);
    }
    /* Same temperature anomaly rule as surprise_observe, before update. */
    unsigned int e=(unsigned int)(body_abs(dt*16-t->mean[a])+15)/16u;
    if(body_abs(dt)>=24||(t->count[a]>=4&&e>=12&&e>4u*t->spread[a]+4u)){
        b->rejected++;return;
    }
    if(!n){b->range_mean[a]=(short)target;b->range_spread[a]=0;}
    else{
        b->range_mean[a]=(short)body_move_quarter(old,target);
        int spread=(err+15)/16;if(spread>255)spread=255;
        b->range_spread[a]=(unsigned char)body_move_quarter(b->range_spread[a],spread);
    }
    if(n<255)b->range_count[a]++;
}
/* Confidence gate: at least four samples for each channel, modest residuals.
 * The model supplies a bounded one-step bonus to learned Q, never a hard
 * movement rule. Use only sampled Q cells. Random decisions stay random.
 * Score all candidates on the same current sensor readings. */
static inline struct choice body_choose(volatile struct body_memory *b,
    const volatile struct surprise_memory *t,const volatile struct avoid_memory *m,
    unsigned int state,unsigned int temp,unsigned int range,unsigned int rng,
    unsigned int exploration,unsigned int enabled){
    struct choice c=avoid_choose_rate(m,state,rng,1,exploration);
    if(c.kind!=2)return c;
    unsigned int original=c.selected,best=original,have=0;
    int best_score=-32768;
    for(unsigned int i=0;i<TD_ACTIONS;i++){
        unsigned int a=(i+((rng>>8)&15u))&15u;
        if(!(m->visited[state]&(1u<<a)))continue;
        int score=m->q[state][a];
        if(t->count[a]>=4&&b->range_count[a]>=4&&t->spread[a]<=4&&b->range_spread[a]<=32){
            int nt=body_clamp_adc((int)temp+t->mean[a]/16);
            int nr=body_clamp_adc((int)range+b->range_mean[a]/16);
            int bonus=td_reward(temp,(unsigned int)nt)+proximity_reward(range,(unsigned int)nr);
            if(bonus>128)bonus=128;
            if(bonus<-128)bonus=-128;
            score+=bonus;have=1;b->candidates++;
        }
        if(score>best_score){best_score=score;best=a;}
    }
    if(have){b->used++;if(best!=original)b->changed++;}
    if(enabled&&have){c.selected=best;c.proposed=best;c.score=best_score;}
    return c;
}
#endif
