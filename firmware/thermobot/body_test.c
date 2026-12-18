/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#include <assert.h>
#include "body.h"
int main(void){
    struct body_memory b;struct surprise_memory t;struct avoid_memory m;
    assert(sizeof(b)==100);body_reset(&b);surprise_reset(&t);avoid_reset(&m);
    for(unsigned int i=0;i<8;i++){
        body_observe(&b,&t,2,2,10);assert(!surprise_observe(&t,2,2));
        body_observe(&b,&t,3,-2,-10);assert(!surprise_observe(&t,3,-2));
    }
    assert(b.range_mean[2]==160&&b.range_mean[3]==-160);
    assert(b.scored==8&&b.error_temp==0&&b.error_range==0);
    assert(b.baseline_temp==256&&b.baseline_range==1280);
    body_observe(&b,&t,2,30,500);
    assert(b.rejected==1&&b.range_mean[2]==160&&b.range_count[2]==8);
    m.visited[0]=(1u<<2)|(1u<<3);m.q[0][2]=0;m.q[0][3]=5;
    struct choice control=body_choose(&b,&t,&m,0,400,600,0x00010000u,3,0);
    struct choice model=body_choose(&b,&t,&m,0,400,600,0x00010000u,3,1);
    assert(control.selected==3&&model.selected==2&&model.kind==2);
    assert(b.used==2&&b.changed==2);
    struct choice random=body_choose(&b,&t,&m,0,400,600,0x00000003u,3,1);
    assert(random.kind==1&&random.selected==3);
    b.range_spread[2]=255;b.range_spread[3]=255;
    assert(body_choose(&b,&t,&m,0,400,600,0x00010000u,3,1).selected==3);
    return 0;
}
