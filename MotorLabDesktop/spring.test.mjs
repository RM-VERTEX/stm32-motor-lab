import assert from 'node:assert/strict'
import {step,sliderTransform} from './src/spring.js'

for(const fps of [30,60,90,120,144,240]){
  let x=50,v=0,w=100,wv=0
  const advance=(target,width,dt)=>{
    ;[x,v]=step(x,v,target,dt)
    ;[w,wv]=step(w,wv,width,dt)
    const transform=sliderTransform(x,v,w,100)
    assert.ok(!/NaN|Infinity/.test(transform))
    const scale=Number(transform.split('scaleX(')[1].slice(0,-1))
    assert.ok(scale>0 && scale*100<=w*1.38+1e-6)
    return transform
  }
  for(const [center,width] of [[475,70],[50,100],[250,100],[150,100],[475,70]]){
    const before=[x,w,wv]
    const velocity=v
    advance(center,width,0)
    assert.ok(Math.abs(v-velocity)<1e-8)
    assert.ok([x,w,wv].every((value,i)=>Math.abs(value-before[i])<1e-8))
    for(let i=0;i<Math.ceil(fps*.055);i++)advance(center,width,1/fps)
  }
  for(let i=0;i<fps*.95;i++)advance(150,100,1/fps)
  assert.deepEqual([x,v,w,wv],[150,0,100,0])
  assert.equal(sliderTransform(x,v,w,100),'translate3d(100px,0,0) scaleX(1)')
  console.log('PASS',fps,'Hz')
}

