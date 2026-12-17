/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#include <assert.h>
#include "policy.h"
int main(void){
    struct sensor_memory m;
    struct policy_report r;
    struct choice c;
    memory_reset(&m);policy_reset(&r);
    c=choose_action(&m,400,0x00010003u,1);
    assert(c.kind==3&&c.selected==3&&c.proposed==16);
    memory_observe(&m,5,10,8,0,0);memory_observe(&m,5,10,8,0,0);
    memory_observe(&m,10,5,-8,0,0);memory_observe(&m,10,5,-8,0,0);
    memory_observe(&m,0,0,0,0,0);memory_observe(&m,0,0,0,0,0);
    c=choose_action(&m,400,0x00010003u,1);
    assert(c.kind==2&&c.selected==9&&c.proposed==9);
    policy_record(&r,c);
    c=choose_action(&m,560,0x00010003u,1);
    assert(c.kind==2&&c.selected==6);
    policy_record(&r,c);
    c=choose_action(&m,490,0x00010003u,1);
    assert(c.kind==2&&c.selected==0);
    c=choose_action(&m,400,0x00000003u,1);
    assert(c.kind==1&&c.selected==3&&c.proposed==9);
    policy_record(&r,c);
    c=choose_action(&m,400,0x00010003u,0);
    assert(c.kind==0&&c.selected==3&&c.proposed==9);
    policy_record(&r,c);
    const struct policy_stats *s=&r.slot[r.active];
    assert(s->steps==4&&s->exploit==2&&s->explore==1&&s->random==1);
    return 0;
}
