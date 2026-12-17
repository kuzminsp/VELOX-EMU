/* SPDX-License-Identifier: MIT OR Apache-2.0 */
#include <assert.h>
#include "experience.h"
int main(void){
    struct avoid_memory m;
    struct experience_report r;
    struct experience_blob b={0};
    assert(sizeof(b)==628&&sizeof(r)==28);
    assert(experience_crc((const unsigned char*)"123456789",9)==0xcbf43926u);
    avoid_reset(&m);experience_reset(&r);
    b.magic=EXPERIENCE_MAGIC;b.version=1;b.length=EXPERIENCE_BYTES;
    b.q[3][5]=123;b.visited[3]=1u<<5;
    b.crc=experience_crc((const unsigned char*)&b.q[0][0],EXPERIENCE_BYTES);
    assert(experience_load(&m,&r,&b)&&r.accepted&&r.restored==1&&m.q[3][5]==123);
    assert(m.updates==0&&m.occupied==1);
    b.q[3][5]=124;assert(!experience_load(&m,&r,&b)&&m.q[3][5]==123);
    b.q[0][0]=12;b.crc=experience_crc((const unsigned char*)&b.q[0][0],EXPERIENCE_BYTES);
    assert(!experience_load(&m,&r,&b)&&m.q[0][0]==0);
    assert(experience_rate(&r,490,600,0,0)==7);
    for(unsigned int i=0;i<15;i++)assert(experience_rate(&r,400,600,0,1)==3);
    assert(experience_rate(&r,400,600,0,1)==1);
    assert(experience_rate(&r,400,600,1,1)==3);
    assert(avoid_choose_rate(&m,3,0x00020001u,1,1).kind==1);
    assert(avoid_choose_rate(&m,3,0x00020001u,1,7).kind==2);
    return 0;
}
