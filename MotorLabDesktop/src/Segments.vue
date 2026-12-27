<script setup>
import {ref, watch, onMounted, onBeforeUnmount} from 'vue'
import {step} from './spring.js'
const props=defineProps({items:Array,icons:Array,active:Number,label:String})
const emit=defineEmits(['select'])
const rail=ref(), slider=ref()
const reduce=matchMedia('(prefers-reduced-motion: reduce)')
let x=0,v=0,width=0,wv=0,to=0,size=0,frame=0,time=0,observer,measured=false
function paint(){
 const el=slider.value
 el.style.transform='translate3d('+x+'px,0,0)'
 el.style.width=width+'px'
 el.style.visibility='visible'
}
function tick(now){
 const dt=Math.max(0,(now-time)/1000)
 time=now
 ;[x,v]=step(x,v,to,dt)
 ;[width,wv]=step(width,wv,size,dt)
 paint()
 frame=x===to && width===size && !v && !wv ? 0 : requestAnimationFrame(tick)
}
function aim(snap=false){
 const button=rail.value?.querySelectorAll('button')[props.active]
 if(!button?.offsetWidth)return
 to=button.offsetLeft;size=button.offsetWidth
 if(snap||!measured||reduce.matches){
   cancelAnimationFrame(frame);frame=v=wv=0;x=to;width=size;measured=true;paint()
 }else if(!frame){
   time=performance.now();frame=requestAnimationFrame(tick)
 }
}
function align(){aim(true)}
function key(e){
 const i=props.active,n=props.items.length
 const next={ArrowLeft:(i+n-1)%n,ArrowRight:(i+1)%n,Home:0,End:n-1}[e.key]
 if(next==null)return
 e.preventDefault();rail.value.querySelectorAll('button')[next].focus();emit('select',next)
}
watch(()=>props.active,()=>aim(),{flush:'post'})
onMounted(()=>{
 align();observer=new ResizeObserver(align);observer.observe(rail.value)
 for(const button of rail.value.querySelectorAll('button'))observer.observe(button)
 reduce.addEventListener('change',align)
})
onBeforeUnmount(()=>{observer.disconnect();cancelAnimationFrame(frame);reduce.removeEventListener('change',align)})
</script>
<template>
<nav class="segments" ref="rail" :aria-label="label" @keydown="key">
 <span class="slider" aria-hidden="true" ref="slider"></span>
 <button v-for="(item,i) in items" :key="item" :aria-pressed="active===i" :tabindex="active===i?0:-1" @click="emit('select',i)">
 <el-icon v-if="icons"><component :is="icons[i]"/></el-icon>{{item}}</button>
</nav>
</template>
<style scoped>
.segments{position:relative;isolation:isolate;overflow:hidden;background:var(--track)}
.slider{position:absolute;left:0;top:4px;bottom:4px;visibility:hidden;pointer-events:none;will-change:transform;border-radius:8px;background:var(--thumb);box-shadow:0 2px 6px #10254e18,0 0 0 1px #5871a315}
button{position:relative;white-space:nowrap;color:var(--muted);transition:color .16s ease,transform .22s cubic-bezier(.22,1.5,.5,1)}
button[aria-pressed=true],button:hover{color:var(--accent)}
button:active{transform:scale(.96)}
button:focus-visible{outline:2px solid var(--accent);outline-offset:-2px}
button .el-icon{transition:transform .32s cubic-bezier(.2,1.7,.4,1)}
button[aria-pressed=true] .el-icon{transform:scale(1.12)}
@media(prefers-reduced-motion:reduce){button,button .el-icon{transition:none}}
</style>
