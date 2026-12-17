/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#ifndef THERMOBOT_EXPERIENCE_H
#define THERMOBOT_EXPERIENCE_H
#include "avoid.h"
#define EXPERIENCE_MAGIC 0x56455831u
#define EXPERIENCE_BYTES 612u
struct experience_blob {
    unsigned int magic,version,length,crc;
    short q[AVOID_STATES][TD_ACTIONS];
    unsigned short visited[AVOID_STATES];
};
struct experience_report {
    unsigned int accepted,restored,crc,stall,low_rate,normal_rate,high_rate;
};
static inline unsigned int experience_crc(const volatile unsigned char *p,unsigned int n){
    unsigned int crc=0xffffffffu;
    for(unsigned int i=0;i<n;i++){
        crc^=p[i];
        for(unsigned int b=0;b<8;b++)crc=(crc>>1)^(0xedb88320u& (0u-(crc&1u)));
    }
    return ~crc;
}
static inline void experience_reset(volatile struct experience_report *r){
    r->accepted=0;r->restored=0;r->crc=0;r->stall=0;
    r->low_rate=0;r->normal_rate=0;r->high_rate=0;
}
/* Validate all values before modifying the live table. Fresh boot counters
 * are not transplanted. Firmware never programs flash in this experiment. */
static inline unsigned int experience_load(volatile struct avoid_memory *m,
    volatile struct experience_report *r,const volatile struct experience_blob *b){
    if(b->magic!=EXPERIENCE_MAGIC||b->version!=1||b->length!=EXPERIENCE_BYTES)return 0;
    unsigned int crc=experience_crc((const volatile unsigned char *)&b->q[0][0],EXPERIENCE_BYTES);
    if(crc!=b->crc)return 0;
    unsigned int count=0;
    for(unsigned int s=0;s<AVOID_STATES;s++){
        unsigned int mask=b->visited[s];
        for(unsigned int a=0;a<TD_ACTIONS;a++){
            int q=b->q[s][a];unsigned int known=(mask>>a)&1u;
            if(q>TD_LIMIT||q<-TD_LIMIT||(!known&&q!=0))return 0;
            count+=known;
        }
    }
    for(unsigned int s=0;s<AVOID_STATES;s++){
        m->visited[s]=b->visited[s];
        for(unsigned int a=0;a<TD_ACTIONS;a++)m->q[s][a]=b->q[s][a];
    }
    m->occupied=count;r->accepted=1;r->restored=count;r->crc=crc;
    return 1;
}
/* Innate exploration pressure. No environment change flag is given.
 * 1/8 in comfort with clearance, 1/2 if stagnant, 1/4 otherwise. */
static inline unsigned int experience_rate(volatile struct experience_report *r,
    unsigned int temp,unsigned int range,int reward,unsigned int has_previous){
    if(has_previous){
        if(reward>0)r->stall=0;
        else if(r->stall<32)r->stall++;
    }
    if(thermal_deficit((int)temp)==0&&range>=AVOID_NEAR){r->low_rate++;return 7;}
    if(r->stall>=16){r->high_rate++;return 1;}
    r->normal_rate++;return 3;
}
#endif
