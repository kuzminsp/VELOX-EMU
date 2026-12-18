/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#include <assert.h>
#include "plan.h"
int main(void){
    struct plan_memory p;struct trust_memory r;struct body_memory b;
    struct surprise_memory t;struct avoid_memory m;
    assert(sizeof(p)==8);plan_reset(&p);trust_reset(&r);body_reset(&b);surprise_reset(&t);avoid_reset(&m);
    /* Two first actions: a=0 warms +1, a=1 warms +2. A second
     * action is known in the predicted warming state only. */
    for(unsigned int a=0;a<3;a++){
        t.count[a]=4;b.range_count[a]=4;r.confidence[a]=0x7eu;t.mean[a]=16;
    }
    t.mean[1]=32;t.mean[2]=64;
    unsigned int state=avoid_state(400,0,600),next=avoid_state(401,1,600);
    m.visited[state]=3;m.q[state][0]=20;m.q[state][1]=0;
    m.visited[next]=1u<<2;m.q[next][2]=10;
    struct choice c=plan_choose(&p,&r,&b,&t,&m,state,400,600,0x10000,3,0);
    assert(c.kind==2&&c.selected==0&&p.considered==1);
    c=plan_choose(&p,&r,&b,&t,&m,state,400,600,3,3,1);
    assert(c.kind==1&&c.selected==3&&p.considered==1);
    struct plan_candidate v=plan_predict(&r,&b,&t,&m,state,400,600,1);
    assert(v.valid&&v.temp==402&&v.range==600&&v.score==32);
    r.confidence[0]=r.confidence[1]=r.confidence[2]=0x77;
    c=plan_choose(&p,&r,&b,&t,&m,state,400,600,0x10000,3,1);
    assert(c.selected==0&&p.considered==1);
    return 0;
}
