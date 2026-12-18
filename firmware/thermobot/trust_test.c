/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#include <assert.h>
#include "trust.h"
int main(void){
    struct trust_memory r;struct body_memory b;struct surprise_memory t;struct avoid_memory m;
    assert(sizeof(r)==32);
    trust_reset(&r);body_reset(&b);surprise_reset(&t);avoid_reset(&m);
    assert(trust_step(0,32,32)==1);
    assert(trust_step(1,32,0)==-1);
    assert(trust_step(-7,32,0)==-7);
    assert(trust_step(7,32,32)==7);
    assert(trust_step(4,0,0)==3);
    assert(trust_weight(-40,2)==-10&&trust_weight(40,5)==20&&trust_weight(40,8)==40);
    t.count[2]=4;b.range_count[2]=4;t.mean[2]=32;b.range_mean[2]=160;
    for(unsigned int i=0;i<8;i++)trust_observe(&r,&b,&t,2,2,0);
    assert(trust_temp(&r,2)==7&&trust_range(&r,2)==-7&&r.scored==8);
    m.visited[0]=(1u<<2)|(1u<<3);m.q[0][3]=5;
    struct choice control=trust_choose(&r,&b,&t,&m,0,400,600,0x10000,3,0);
    struct choice guided=trust_choose(&r,&b,&t,&m,0,400,600,0x10000,3,2);
    assert(control.selected==3&&guided.selected==2);
    assert(r.temp_used==2&&r.range_used==0&&r.changes==2);
    trust_observe(&r,&b,&t,2,30,0);
    assert(trust_temp(&r,2)==0&&trust_range(&r,2)==0);
    assert(trust_choose(&r,&b,&t,&m,0,400,600,0x10000,3,2).selected==3);
    assert(trust_choose(&r,&b,&t,&m,0,400,600,3,3,2).selected==3);
    return 0;
}
