/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#ifndef THERMOBOT_TRUST_H
#define THERMOBOT_TRUST_H
#include "body.h"
/* Per action, per channel: evidence that the learned forecast beats
 * zero change. Signed saturating score [-7,7], initially unknown (0).
 * Only pre-update, ordinary, supported samples contribute. */
struct trust_memory {
    unsigned char confidence[TD_ACTIONS];
    unsigned int temp_used,range_used,changes,scored;
};
static inline void trust_reset(volatile struct trust_memory *r){
    r->temp_used=r->range_used=r->changes=r->scored=0;
    for(unsigned int a=0;a<TD_ACTIONS;a++){r->confidence[a]=0x77u;}
}
static inline int trust_temp(const volatile struct trust_memory *r,unsigned int a){return (int)(r->confidence[a]&15u)-7;}
static inline int trust_range(const volatile struct trust_memory *r,unsigned int a){return (int)(r->confidence[a]>>4)-7;}
static inline signed char trust_step(int old,int prediction,int actual){
    int e=body_abs(actual-prediction),base=body_abs(actual);
    if(e<base){if(old<7)old++;}
    else if(e>base){old-=2;if(old<-7)old=-7;}
    else if(old>0)old--;
    else if(old<0)old++;
    return (signed char)old;
}
static inline void trust_observe(volatile struct trust_memory *r,
    const volatile struct body_memory *b,const volatile struct surprise_memory *t,
    unsigned int a,int dt,int dr){
    unsigned int e=(unsigned int)(body_abs(dt*16-t->mean[a])+15)/16u;
    if(body_abs(dt)>=24||(t->count[a]>=4&&e>=12&&e>4u*t->spread[a]+4u)){
        trust_temp(r,a)=0;trust_range(r,a)=0;return;
    }
    if(t->count[a]<4||b->range_count[a]<4)return;
    r->scored++;
    int ct=trust_step(trust_temp(r,a),t->mean[a],dt*16);
    int cr=trust_step(trust_range(r,a),b->range_mean[a],dr*16);
    r->confidence[a]=(unsigned char)(((cr+7)<<4)|(ct+7));
}
/* Positive reliability gives a quarter, half, or full weight.
 * Work with shifts/divisions by constants on RV32E; no soft divide. */
static inline int trust_weight(int bonus,int confidence){
    if(confidence<=0)return 0;
    if(confidence<=2)return bonus/4;
    if(confidence<=5)return bonus/2;
    return bonus;
}
static inline struct choice trust_choose(volatile struct trust_memory *r,
    volatile struct body_memory *b,const volatile struct surprise_memory *t,
    const volatile struct avoid_memory *m,unsigned int state,unsigned int temp,
    unsigned int range,unsigned int rng,unsigned int exploration,unsigned int mode){
    struct choice c=avoid_choose_rate(m,state,rng,1,exploration);
    if(c.kind!=2)return c;
    unsigned int original=c.selected,best=original,fixed=original,have=0,have_fixed=0;
    unsigned int used_t=0,used_r=0;
    int best_score=-32768,fixed_score=-32768;
    for(unsigned int i=0;i<TD_ACTIONS;i++){
        unsigned int a=(i+((rng>>8)&15u))&15u;
        if(!(m->visited[state]&(1u<<a)))continue;
        int base=m->q[state][a],bonus=0,fb=0;
        if(t->count[a]>=4&&b->range_count[a]>=4){
            int nt=body_clamp_adc((int)temp+t->mean[a]/16);
            int nr=body_clamp_adc((int)range+b->range_mean[a]/16);
            int rt=td_reward(temp,(unsigned int)nt)-td_reward(temp,temp);
            int rr=proximity_reward(range,(unsigned int)nr)-proximity_reward(range,range);
            if(t->spread[a]<=4&&trust_temp(r,a)>0){bonus+=trust_weight(rt,trust_temp(r,a));used_t=1;have=1;}
            if(b->range_spread[a]<=32&&trust_range(r,a)>0){bonus+=trust_weight(rr,trust_range(r,a));used_r=1;have=1;}
            if(t->spread[a]<=4&&b->range_spread[a]<=32){
                fb=td_reward(temp,(unsigned int)nt)+proximity_reward(range,(unsigned int)nr);
                have_fixed=1;b->candidates++;
            }
        }
        if(bonus>128)bonus=128;
        if(bonus<-128)bonus=-128;
        if(fb>128)fb=128;
        if(fb<-128)fb=-128;
        if(base+bonus>best_score){best_score=base+bonus;best=a;}
        if(base+fb>fixed_score){fixed_score=base+fb;fixed=a;}
    }
    if(have_fixed){b->used++;if(fixed!=original)b->changed++;}
    r->temp_used+=used_t;r->range_used+=used_r;
    if(have&&best!=original)r->changes++;
    if(mode==1&&have_fixed){c.selected=fixed;c.proposed=fixed;c.score=fixed_score;}
    if(mode==2&&have){c.selected=best;c.proposed=best;c.score=best_score;}
    return c;
}
#endif
