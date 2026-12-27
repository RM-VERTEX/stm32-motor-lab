<script setup>
import 'element-plus/theme-chalk/dark/css-vars.css'
import Segments from './Segments.vue'
import {Setting,Sunny,Moon,Monitor,Select} from '@element-plus/icons-vue'
import {ref,reactive,computed,shallowRef,onMounted,onUnmounted,watch,nextTick} from 'vue'
import {ElMessage,ElMessageBox} from 'element-plus'
import {Odometer,VideoPlay,Connection,DataAnalysis,Download,Delete,Refresh,TrendCharts,SwitchButton} from '@element-plus/icons-vue'
import {getCurrentWindow} from '@tauri-apps/api/window'
import {GraphicComponent} from 'echarts/components'
import {invoke,Channel} from '@tauri-apps/api/core'
import * as echarts from 'echarts/core'
import {initial,diagnose,diagnosticOption} from './diagnostics.js'
import {LineChart,ScatterChart} from 'echarts/charts'
import {TooltipComponent,GridComponent,LegendComponent} from 'echarts/components'
import {CanvasRenderer} from 'echarts/renderers'
echarts.use([GraphicComponent,ScatterChart,LineChart,TooltipComponent,GridComponent,LegendComponent,CanvasRenderer])
const desktop=getCurrentWindow()
const maximized=ref(false)
async function refreshWindow(){maximized.value=await desktop.isMaximized()}
function drag(e){
 if(e.button!==0 || e.target.closest('button,nav'))return
 if(e.detail===2)desktop.toggleMaximize()
 else desktop.startDragging()
}
const now=ref(new Date().toTimeString().slice(0,8))
let wallClock
const settings=ref(false)
const themes=['浅色','深色','跟随系统'], themeIcons=[Sunny,Moon,Monitor], keys=['light','dark','system']
const system=matchMedia('(prefers-color-scheme: dark)')
const systemDark=ref(system.matches)
const preference=ref(keys.includes(localStorage.getItem('motorlab-theme'))?localStorage.getItem('motorlab-theme'):'system')
const dark=computed(()=>preference.value==='dark'||(preference.value==='system'&&systemDark.value))
function systemChanged(e){systemDark.value=e.matches}
function applyTheme(){
 document.documentElement.classList.toggle('dark',dark.value)
 document.documentElement.style.colorScheme=dark.value?'dark':'light'
}
applyTheme()
watch(preference,v=>localStorage.setItem('motorlab-theme',v))
watch(dark,()=>{applyTheme();nextTick(plot)})
function navigate(i){
 if(i===4){settings.value=true;return}
 settings.value=false
 switchMode(i)
 nextTick(()=>{chart.resize();plot()})
}
const modes=['实时测速','模拟演练','设备自检','记录分析','设置'],icons=[Odometer,VideoPlay,Connection,DataAnalysis,Setting]
const mode=ref(0), ready=ref(false),busy=ref(false),paused=ref(false),portList=ref([]),tab=ref('波形'),logs=ref([]),drawer=ref(false)
const cfg=reactive({a:30,b:68,c:198.86,seconds:30,smooth:true,port:'SWD',baud:9600,address:0,listen:true,isolated:false,sign:-1,first:12,reverse:12,step:1,scenario:0,bus:12,limit:7.2})
const scenes=['正常起转','模拟断线','方向相反','运动中停滞','首档无响应']
const speedMode=computed(()=>mode.value===0),hand=computed(()=>mode.value===2),analysis=computed(()=>mode.value===3)
const cap=computed(()=>Math.min(100,Math.floor(cfg.limit*100/cfg.bus+1e-9)))
const rows=shallowRef([]),last=shallowRef({}),handState=ref({}),results=ref([]),page=ref(1),stats=reactive({...initial,min:Infinity,max:0,sum:0,n:0})
const factor=computed(()=>cfg.a*68/(cfg.b*30)),fmt=(v,d=2)=>Number.isFinite(v)?Number(v.toFixed(d)).toString():'—'
const rpm=r=>r.valid?r.rpm*factor.value:null
const displayRpm=r=>r.held?r.rpm*factor.value:rpm(r)
const velocity=r=>r.valid&&cfg.c?rpm(r)*cfg.c/60000:null
const ms=r=>r.ms==null?'—':(r.ms/1000).toFixed(2)
const logsText=computed(()=>logs.value.join('\n'))
const chartEl=ref(), fileInput=ref()
let chart,observer,clock,channel,serial=0,active=0,buffer=[],logAt=0,playing,requests=new Map()
function note(msg){logs.value.push(new Date().toLocaleTimeString('zh-CN',{hour12:false})+'   '+msg);if(logs.value.length>2000)logs.value.shift()}
function fail(e){const msg=String(e);note(msg);ElMessage.error(msg)}
function send(op,payload={},callback){
 const id=++serial
 if(callback)requests.set(id,callback)
 invoke('request',{data:{op,id,...payload}}).catch(e=>{requests.delete(id);if(active===id)stop();fail(e)})
 return id
}
function receive(r){
 if(r.offline){ready.value=false;stop();fail('通信服务已退出，请重新启动应用');return}
 if(requests.has(r.token)){const fn=requests.get(r.token);requests.delete(r.token);if(r.error){if(r.token===active)stop();fail(r.error)}else fn(r);return}
 if(r.token!==active)return
 if(r.error){stop();fail(r.error);return}
 if(hand.value){
   handState.value=r
   if(r.wrong){stop();fail('检测到反向先转，请按正向、反向顺序重试');return}
 }
 add(r)
 if(hand.value&&r.reverse){stop();note('双向转动已识别，请人工确认无卡滞')}
}
const views=computed(()=>speedMode.value||last.value.angle!=null?['波形','采样记录','诊断']:['波形','采样记录'])
function add(r){
 if(r.angle!=null){
   const event=diagnose(r,buffer.at(-1),stats)
   if(event)note(event)
   if(!r.valid&&!r.held&&buffer.at(-1)?.held) ElMessage.warning('测速持续无效，已停止补值')
 }
 if(!buffer.length)note('开始接收数据')
 if(r.valid){stats.n++;stats.sum+=r.rpm;stats.min=Math.min(stats.min,r.rpm);stats.max=Math.max(stats.max,r.rpm)}
 if(speedMode.value&&r.ms>=logAt){logAt=r.ms+5000;note(fmt(rpm(r))+' RPM · '+fmt(velocity(r),3)+' m/s · PWM '+r.pwm+'%')}
 buffer.push(r);last.value=r
}
function clear(){
 if(!speedMode.value&&tab.value==='诊断')tab.value='波形'
 buffer=[];rows.value=[];last.value={};handState.value={};page.value=1;logAt=0;paused.value=false
 Object.assign(stats,{...initial,min:Infinity,max:0,sum:0,n:0});plot()
}
async function confirmClear(){
 if(buffer.length)try{await ElMessageBox.confirm('本轮数据将清空，已导出的文件不受影响。','清空采样记录',{type:'warning'})}catch{return false}
 clear();return true
}
function stop(){
 clearInterval(playing);requests.delete(active)
 if(active&&ready.value)send('stop')
 if(busy.value)note('已停止采集 · '+buffer.length+' 帧')
 busy.value=false;paused.value=false;active=0;sync()
}
const saved=new Map()
function switchMode(n){
 if(n===mode.value)return
 stop()
 saved.set(mode.value,{buffer,last:last.value,stats:{...stats},hand:handState.value,results:results.value})
 mode.value=n;tab.value='波形';cfg.isolated=false;clear();results.value=[]
 const s=saved.get(n)
 if(s){buffer=s.buffer;last.value=s.last;Object.assign(stats,s.stats);handState.value=s.hand;results.value=s.results;sync()}
 if(n===2)ports()
 nextTick(plot)
}
function ports(){send('ports',{},r=>portList.value=r.ports)}
async function start(){
 if(busy.value)return stop()
 const n=mode.value
 if(!await confirmClear()||n!==mode.value)return
 busy.value=true;note('连接 '+(hand.value?cfg.port:'ST-Link'))
 active=send(hand.value?'hand':'speed',{...cfg})
}
async function simulate(dir){
 if(!cap.value||!Number.isFinite(cap.value)){fail('请检查供电电压与电压上限');return}
 if(!await confirmClear())return
 busy.value=true;const first=Math.min(cap.value,dir>0?cfg.first:cfg.reverse)
 active=send('demo',{...cfg,dir,first},r=>{
  const queue=r.samples;let index=0
  playing=setInterval(()=>{
   if(index<queue.length){const s=queue[index++];add({ms:s.Ms,deg:s.Position,pwm:s.Pwm,count:s.Count})}
   else {finish(r);stop()}
  },40)
 })
}
function finish(r){
 results.value=[...results.value.filter(x=>x.dir!==r.dir),{dir:r.dir,min:r.min,failed:r.failed,trials:r.trials,demo:r.demo}]
 note((r.dir===1?'正转':'反转')+' · 最低起转 '+(r.min??'—')+'%')
}
async function analyze(file){
 if(!file)return
 if(file.size>12000000)return fail('文件超过 12 MB')
 const text=await file.text()
 if(!analysis.value)return
 if(text.replace(/^\uFEFF/,'').startsWith('elapsed_ms,wheel_rpm,')){
   const data=text.trim().split(/\r?\n/).slice(1).map(l=>l.split(',').map((x,i)=>i>=10&&x===''?null:Number(x)))
   if(!data.length||data.some((v,i)=>v.length<4||!v.slice(0,4).every(Number.isFinite)||v[0]<0||i&&v[0]<=data[i-1][0]))return fail('测速记录格式错误')
   clear();results.value=[]
   data.forEach(v=>add({ms:v[0],deg:v[2]?v[1]:null,pwm:v[3],imported:true,...([10,12,13,14].every(i=>Number.isFinite(v[i]))?{rpm:v[2]?v[1]:(Number.isFinite(v[18])?v[18]:0),valid:!!v[2],angle:v[10],raw:v[11],gap:v[12],state:v[13],errors:v[14],seq:v[15]}:{})}))
   sync();note('已载入转速记录 '+file.name);return
 }
 busy.value=true
 active=send('analyze',{text,sign:cfg.sign},r=>{
   clear();for(const s of r.samples)add({ms:s.Ms,deg:s.Position,count:s.Count,pwm:s.Pwm})
   finish(r);stop()
 })
}
function save(text,csv=false){send('save',{text,dir:csv?1:0},()=>ElMessage.success('已保存'))}
function exportRows(){
 const snapshot=buffer
 let header=speedMode.value?'elapsed_ms,wheel_rpm,speed_valid,pwm_percent,m_s,km_h,board_rpm,encoder_teeth,wheel_teeth,circumference_mm,angle_count,raw_wheel_rpm,gap_ms,state,encoder_errors,seq,missed,reason,estimated_wheel_rpm':hand.value?'ms,angleCount,degrees':last.value.imported?'elapsed_ms,wheel_rpm,speed_valid,pwm_percent':'ms,angleCount,pwmPercent,source'
 const body=snapshot.map(r=>speedMode.value?[r.ms,rpm(r),+r.valid,r.pwm,velocity(r),r.valid&&cfg.c?velocity(r)*3.6:null,r.valid?r.rpm:null,cfg.a,cfg.b,cfg.c,r.angle,r.raw==null?null:r.raw*factor.value,r.gap,r.state,r.errors,r.seq,r.missed,r.reason,r.held?displayRpm(r):null]:hand.value?[r.ms,r.count,r.deg]:r.imported?[r.ms,r.deg,+(r.deg!=null),r.pwm]:[r.ms,r.count,r.pwm,mode.value===1||results.value.find(x=>x.dir===Math.sign(r.pwm))?.demo?'DEMO':'FILE'])
 save([header,...body.map(r=>r.join(','))].join('\r\n'),true)
}
function sync(){
 if(paused.value)return
 if(buffer.length!==rows.value.length){rows.value=buffer.slice();plot()}
}
const pageSize=10
function drawTable(){
 const speed=speedMode.value, imported=last.value.imported
 const headers=['时间 ms',speed||imported?'转速 RPM':'角度 °']
 if(speed)headers.push('车速 m/s','车速 km/h')
 else if(!imported)headers.push('编码器计数')
 if(!hand.value)headers.push('PWM %')
 const offset=(page.value-1)*pageSize
 const data=rows.value.slice(offset,offset+pageSize).map(r=>{
   const values=[r.ms,(r.held?'估 ':'')+fmt(speed?displayRpm(r):r.held?r.rpm:r.deg)]
   if(speed)values.push(fmt(velocity(r),3),velocity(r)==null?'—':fmt(velocity(r)*3.6))
   else if(!imported)values.push(r.count)
   if(!hand.value)values.push(fmt(r.pwm))
   return values
 })
 const width=chart.getWidth(),col=width/headers.length,h=Math.floor(chart.getHeight()/(pageSize+1))
 const cells=[]
 ;[headers,...data].forEach((row,i)=>{
   cells.push({type:'rect',shape:{x:0,y:i*h,width,height:h},style:{fill:dark.value?(i===0?'#242c35':i%2?'#1b2129':'#1f262f'):i===0?'#edf3fd':i%2?'#ffffff':'#f7f9fd'}})
   row.forEach((v,j)=>{
     const x=col*j+12,y=i*h+h/2
     if(i && j===headers.length-1 && !hand.value && Number.isFinite(+v))
       cells.push({type:'rect',shape:{x:x-4,y:y-h*.32,width:(col-20)*Math.min(1,Math.abs(+v)/100),height:h*.64,r:3},style:{fill:dark.value?'#67451d':'#ffe9bd'}})
     cells.push({type:'text',style:{text:String(v),x,y,verticalAlign:'middle',font:i?'13px MiSans':'600 12px MiSans',fill:dark.value?(i&&j===1?'#45aaff':'#e7edf3'):i&&j===1?'#215ed2':'#42516b'}})
   })
 })
 if(!data.length)cells.push({type:'text',left:'center',top:'middle',style:{text:'暂无采样记录',font:'14px MiSans',fill:dark.value?'#9eacbc':'#71829a'}})
 chart.setOption({animation:false,graphic:{elements:cells}},true)
}
function plot(){
 if(!chart||settings.value)return
 if(tab.value==='采样记录')return drawTable()
 const all=rows.value,end=all.at(-1)?.ms||0,span=cfg.seconds*1000
 let i=all.length
 while(i&&all[i-1].ms>=end-span)i--
 const slice=all.slice(i),primary=speedMode.value||last.value.imported?'转速 RPM':'角度 °'
 if(tab.value==='诊断')return chart.setOption(diagnosticOption(slice,end,span,speedMode.value?factor.value:1,dark.value),{replaceMerge:['series']})
 const lines=[[],[]]
 slice.forEach((r,k)=>{
   if(k&&r.ms-slice[k-1].ms>300)lines.forEach(l=>l.push([r.ms-1,null]))
   const value=[r.ms,speedMode.value?displayRpm(r):r.held?r.rpm:r.deg]
   lines[0].push(r.held?{value,symbol:'circle',symbolSize:7,itemStyle:{color:'#ed7345'}}:value);lines[1].push([r.ms,r.pwm])
 })
 chart.setOption({animation:false,textStyle:{fontFamily:"MiSans"},color:dark.value?['#40a9fa','#ffac32']:['#2065ed','#e99518'],grid:{left:60,right:60,top:45,bottom:35},
 legend:{textStyle:{color:dark.value?'#dce6f7':'#42516b'},left:14,top:4,icon:'roundRect',itemWidth:16,itemHeight:4},
 tooltip:{borderColor:dark.value?'#394551':'#dde5ef',backgroundColor:dark.value?'#1b2129':'#fff',textStyle:{color:dark.value?'#ecf3ff':'#263552'},trigger:'axis',confine:true,renderMode:'richText',formatter:p=>p.length?ms({ms:p[0].value[0]})+' s\n'+p.map(s=>s.seriesName+(s.data?.symbol?' (估算) ':'   ')+fmt(s.value[1])).join('\n'):''},
 xAxis:{type:'value',min:end-span,max:end,interval:span/4,axisLabel:{formatter:v=>v===end?'末帧':(v-end)/1000+' s',color:dark.value?'#9eacbc':'#78879e'},splitLine:{show:false},axisLine:{show:false}},
 yAxis:[{type:'value',position:'left',axisLabel:{color:dark.value?'#9eacbc':'#65768d'},axisLine:{onZero:false,show:false},axisTick:{show:false},min:speedMode.value?0:undefined,splitLine:{lineStyle:{color:dark.value?'#303944':'#edf1f6'}}},{type:'value',position:'right',axisLine:{onZero:false},min:speedMode.value?0:-100,max:100,axisLabel:{color:dark.value?'#9eacbc':'#65768d',formatter:'{value}%'},splitLine:{show:false},show:!hand.value}],
 series:lines.slice(0,hand.value?1:2).map((data,j)=>({name:j?'PWM %':primary,type:'line',data,yAxisIndex:j,showSymbol:!j,symbolSize:0,smooth:j?false:cfg.smooth ? .35 : false,step:j?'end':false,lineStyle:{width:2},areaStyle:j?undefined:{opacity:.05}}))},{replaceMerge:['series']})
}
watch(()=>[cfg.a,cfg.b,cfg.c,cfg.seconds,cfg.smooth],()=>{plot();note('换算 '+cfg.a+' / '+cfg.b+' 齿 · '+(cfg.c||'—')+' mm · '+cfg.seconds+' 秒')})
watch(page,()=>{if(tab.value==='采样记录')plot()})
watch(tab,()=>nextTick(()=>{chart.clear();chart.resize();plot()}))
onMounted(async()=>{
 wallClock=setInterval(()=>{now.value=new Date().toTimeString().slice(0,8)},1000)
 Promise.all([document.fonts.load("400 14px MiSans"),document.fonts.load("600 14px MiSans")]).then(()=>{if(chart&&!chart.isDisposed())plot()})
 system.addEventListener('change',systemChanged)
 chart=echarts.init(chartEl.value);refreshWindow();window.addEventListener("resize",refreshWindow);observer=new ResizeObserver(()=>{if(!settings.value){chart.resize();plot()}});observer.observe(chartEl.value);plot()
 clock=setInterval(sync,100)
 channel=new Channel();channel.onmessage=line=>receive(JSON.parse(line))
 try{await invoke('connect',{channel});ready.value=true;note('本机通信服务就绪')}catch(e){fail(e)}
})
onUnmounted(()=>{clearInterval(wallClock);system.removeEventListener('change',systemChanged);window.removeEventListener("resize",refreshWindow);stop();observer.disconnect();clearInterval(clock);chart.dispose()})
</script>
<template>
<header @mousedown="drag"><div class="brand"><b><el-icon><TrendCharts/></el-icon></b> MotorLab <small>2.3</small></div>
<div class="machine-head"><b>{{settings?'设置':modes[mode]}}</b>
<span>{{speedMode?'STM32F103　/　SWD':hand?cfg.port:analysis?'CSV':'DEMO'}}</span>
<span class="lamp" :class="{running:busy}">{{busy?(paused?'后台采集':last.ms!=null?'运行中':'准备中'):'待机'}}</span></div>
<Segments :items="modes" :icons="icons" :active="settings?4:mode" label="主导航" @select="navigate"/>
<span class="state"><i :class="{on:ready}"></i>{{ready?'本机服务就绪':'服务未连接'}}</span>
<time>{{now}}</time><div class="controls">
<button title="最小化" aria-label="最小化" @click="desktop.minimize()"><svg><path d="M2 8h10"/></svg></button>
<button :title="maximized?'还原':'最大化'" :aria-label="maximized?'还原':'最大化'" @click="desktop.toggleMaximize()"><svg><path :d="maximized?'M4 4V2H12V10H10 M2 4H10V12H2Z':'M2 2H12V12H2Z'"/></svg></button>
<button title="关闭" aria-label="关闭" @click="desktop.close()"><svg><path d="M2 2L12 12M12 2L2 12"/></svg></button>
</div></header>
<main v-if="settings" class="preferences">
 <div class="settings-heading"><h2>设置</h2><span v-if="busy">{{modes[mode]}} · 后台运行中</span></div>
 <section>
  <h3>外观主题</h3><p>选择后立即生效，并在本机保存。</p>
  <div class="choices" role="group" aria-label="外观主题">
   <button v-for="(name,i) in themes" :key="name" :class="keys[i]+'Choice'" :aria-pressed="preference===keys[i]" @click="preference=keys[i]">
    <span class="preview"><span v-for="variant in ['day','night']" :key="variant" :class="variant">
     <i/><i/><i/><i/><svg viewBox="0 0 200 50" preserveAspectRatio="none"><path d="M0 41C20 41 22 18 45 23S65 41 84 21S110 26 130 12S160 36 200 6" fill="none" stroke="currentColor" stroke-width="3"/></svg>
    </span></span>
    <span class="choiceLabel"><el-icon><component :is="themeIcons[i]"/></el-icon>{{name}}<el-icon v-if="preference===keys[i]"><Select/></el-icon></span>
   </button>
  </div>
  <p>当前使用{{dark?'深色':'浅色'}}主题{{preference==='system'?'，将随系统外观自动切换。':'。'}}</p>
 </section>
 <section class="font-info"><h3>界面字体</h3><p>本应用使用小米 MiSans 字体 · Regular / Semibold</p></section>
</main>
<main v-show="!settings">
<aside>
<section>
<h3>{{speedMode?'车速换算':hand?'连接配置':'电机参数'}}</h3>
<template v-if="speedMode">
<label>编码器端齿数</label><el-input-number v-model="cfg.a" :min="1" :max="255" :precision="0" controls-position="right"/>
<label>车轮端齿数</label><el-input-number v-model="cfg.b" :min="1" :max="255" :precision="0" controls-position="right"/>
<label>车轮周长 · mm</label><el-input-number v-model="cfg.c" :min="0.01" :max="100000" :precision="2" :step="0.1" controls-position="right"/>
<div class="ratio">传动比 <strong>{{fmt(cfg.b/cfg.a,3)}} : 1</strong></div>
<p>修改参数会重新换算本轮记录。车速为轮速估算值，未补偿打滑。</p>
</template>
<template v-else-if="hand">
<label>数据源 <el-button link :icon="Refresh" @click="ports" :disabled="busy">刷新</el-button></label>
<el-select v-model="cfg.port" :disabled="busy"><el-option value="SWD" label="ST-Link / SWD"/><el-option v-for="p in portList" :key="p" :value="p"/></el-select>
<template v-if="cfg.port!=='SWD'"><label>波特率</label><el-select v-model="cfg.baud" :disabled="busy"><el-option v-for="v in [9600,115200]" :key="v" :value="v"/></el-select>
<label>设备地址</label><el-input-number v-model="cfg.address" :min="0" :max="254" :disabled="busy"/>
<el-checkbox v-model="cfg.listen" :disabled="busy">只监听串口</el-checkbox><p v-if="!cfg.listen">仅限独占直连，发送角度查询。</p></template>
</template>
<template v-else>
<label>驱动供电 · V</label><el-input-number v-model="cfg.bus" :min=".1" :max="1000" :precision="2" controls-position="right" :disabled="busy"/>
<label>平均电压上限 · V</label><el-input-number v-model="cfg.limit" :min=".1" :max="1000" :precision="2" controls-position="right" :disabled="busy"/>
<div class="ratio">理论 PWM 上限 <strong>{{fmt(cap)}}%</strong></div>
<p>仅用于估算，不限制峰值电压或堵转电流。</p>
</template>
<template v-if="!speedMode"><label>正转计数方向</label><el-select v-model="cfg.sign" :disabled="busy"><el-option label="递减" :value="-1"/><el-option label="递增" :value="1"/></el-select></template>
</section>
<section v-if="speedMode||hand"><h3>{{speedMode?'设备与采集':'双向手转'}}</h3>
<p v-if="speedMode">ST-Link / SWD · 只读<br>STM32F103 · Debug 固件</p>
<template v-else><p>先正转再反转，各缓慢转过 30° 以上。</p><el-checkbox v-model="cfg.isolated" :disabled="busy">已物理断开电机动力</el-checkbox></template>
<el-button class="full collect" :type="busy?'danger':'primary'" :icon="SwitchButton" :disabled="!ready||(!busy&&hand&&!cfg.isolated)" @click="start">{{busy?'断开连接':'连接并采集'}}</el-button>
<p>断开只停止采集，不会停止电机。</p>
</section>
<section v-else-if="analysis"><h3>载入记录</h3><p>支持测速 CSV，或含 ms、angleCount、pwmPercent 的单方向记录。</p>
<input type="file" ref="fileInput" hidden accept=".csv" @change="analyze($event.target.files[0]);$event.target.value=''">
<el-button class="full" type="primary" :disabled="busy||!ready" @click="fileInput.click()">导入 CSV</el-button></section>
<section v-else><h3>模拟演练</h3><el-select v-model="cfg.scenario" :disabled="busy"><el-option v-for="(v,i) in scenes" :key="v" :label="v" :value="i"/></el-select>
<label>正转 / 反转起始 PWM %</label><div class="pair"><el-input-number v-for="k in ['first','reverse']" :key="k" v-model="cfg[k]" :min="1" :max="100" :controls="false" :disabled="busy"/></div>
<label>降档步长 %</label><el-input-number v-model="cfg.step" :min=".1" :max="100" :step=".1" :disabled="busy"/>
<div class="buttons"><el-button v-if="busy" @click="stop">停止演练</el-button><template v-else><el-button v-for="d in [1,-1]" :key="d" type="primary" :disabled="!ready" @click="simulate(d)">{{d>0?'正转':'反转'}}</el-button></template></div></section>
</aside>
<article>
<div class="title"><div><h2>{{modes[mode]}}</h2><span>{{['车轮转速与输出占空比','自动逐档降 PWM · 仅本机模拟','编码器双向位移检测','离线文件 · 不向设备写入'][mode]}}</span></div>
<div><el-tag :type="busy?'success':'info'" effect="light">{{busy?(paused?'后台采集中':last.ms!=null?'采集中':'正在连接'):(buffer.length?'已停止':'待开始')}}</el-tag>
<el-button class="hold" :disabled="!busy" @click="paused=!paused;note(paused?'暂停波形':'恢复波形');sync()">{{paused?'继续显示':'暂停显示'}}</el-button>
<el-button :icon="Delete" :disabled="busy||!rows.length" @click="confirmClear().then(ok=>{if(ok)results=[]})">清空</el-button>
<el-button class="download" :icon="Download" :disabled="!rows.length" @click="exportRows">导出 CSV</el-button></div></div>
<div class="metrics" :class="{instrument:speedMode}">
<section v-if="speedMode" class="dial">
<svg viewBox="0 0 110 94" aria-hidden="true">
<path d="M21 83 A45 45 0 1 1 89 83" pathLength="100" stroke="var(--edge)"/>
<path d="M21 83 A45 45 0 1 1 89 83" pathLength="100" stroke="var(--accent)" :stroke-dasharray="(last.pwm??0)+' 100'"/>
</svg><strong>{{fmt(last.pwm)}}</strong><small>PWM %</small></section>
<section><label>{{speedMode||last.imported?'车轮转速':'累计角度'}}</label><strong>{{last.held?'≈':''}}{{fmt(speedMode?displayRpm(last):last.held?last.rpm:last.deg)}} <small>{{speedMode||last.imported?'RPM':'°'}}</small></strong></section>
<section><label>{{speedMode?'估算车速':hand?'编码器计数':'平均电压'}}</label><strong>{{speedMode?fmt(velocity(last),3):hand?last.count??'—':fmt(Math.abs(last.pwm)*cfg.bus/100)}} <small>{{speedMode?'m/s':hand?'cnt':'V'}}</small></strong><p v-if="speedMode">{{velocity(last)!=null?fmt(velocity(last)*3.6):'—'}} km/h</p></section>
<section v-if="!speedMode"><label>{{hand?'正转识别':'PWM 占空比'}}</label><strong>{{hand?(handState.forward?'已通过':'等待'):fmt(last.pwm)}} <small v-if="!hand">%</small></strong></section>
<section><label>{{hand?'反转识别':'采样时长'}}</label><strong>{{hand?(handState.reverse?'已通过':'等待'):ms(last)}} <small v-if="!hand">s</small></strong><p>{{speedMode?stats.n+' / ':''}}{{last.ms!=null?buffer.length:0}} 帧</p></section>
</div>
<section class="chart">
<div class="bar"><Segments class="smallSwitch" :items="views" :active="views.indexOf(tab)" label="数据视图" @select="tab=views[$event]"/>
<div v-if="tab!=='采样记录'"><el-checkbox v-if="tab==='波形'" v-model="cfg.smooth">平滑显示</el-checkbox><el-select v-model="cfg.seconds" style="width:108px" size="small"><el-option v-for="s in [10,30,60,120]" :value="s" :key="s" :label="'最近 '+s+' 秒'"/></el-select></div></div>
<div v-if="tab==='诊断'" class="diagnostic-info">
<div title="按固件角度序号估算，包含上位机读取速度较慢跳过的帧">上位机漏读 {{stats.expected?fmt(100*stats.missed/stats.expected,1)+'%':'—'}}（{{stats.missed}} 帧）</div>
<div>转速无效 {{last.ms!=null?fmt(100*stats.invalid/buffer.length,1)+'%':'—'}}</div>
<div>通信错误 {{last.errors??'—'}}（本次 +{{stats.added}}）</div>
<span>{{stats.event?'最近异常 '+stats.event:'暂无异常记录'}}</span>
</div>
<div class="plot" :class="{diagnostic:tab==='诊断',tableplot:tab==='采样记录'}"><div ref="chartEl" class="canvas"></div><span v-if="!rows.length && tab==='波形'">{{['点击左侧「连接并采集」查看实时波形','选择左侧正转或反转，开始模拟','断开电机动力后连接设备','从左侧导入 CSV 记录'][mode]}}</span></div>
<template v-if="tab==='采样记录'"><el-pagination v-model:current-page="page" :page-size="pageSize" :total="rows.length" layout="prev,pager,next"/></template>
<footer v-if="speedMode">有效转速 · 最小 {{fmt(stats.min*factor)}}　 均值 {{fmt(stats.sum/stats.n*factor)}}　 最大 {{stats.n?fmt(stats.max*factor):'—'}} RPM <b v-if="last.valid===false">{{last.held?'短时估算 · 未计入统计':'测速异常 · 无有效读数'}}</b></footer>
<footer v-else-if="hand">{{handState.reverse?'双向已识别，请人工复核是否有卡滞':'缓慢手转，避免跳圈。'}}</footer>
</section>
<section v-if="results.length" class="result"><div class="bar"><h3>起转分析</h3><el-button link type="primary" @click="save(JSON.stringify(results,null,2))">导出报告</el-button></div>
<div v-for="r in results" :key="r.dir"><b>{{r.demo?'模拟 · ':''}}{{r.dir>0?'正转':'反转'}}　最低起转 {{r.min??'—'}}%　未确认 {{r.failed??'—'}}%</b>
<div><el-tag v-for="t in r.trials" :key="t.Duty" :type="t.Duty>cap?'warning':t.Started?'success':'danger'" :title="t.Reason+' · '+fmt(t.Degrees)+'°'">{{t.Duty}}% · {{fmt(t.Duty*cfg.bus/100)}} V {{t.Duty>cap?'超限':t.Started?'✓':'?'}}</el-tag></div></div></section>
<section class="logs"><div class="bar"><el-button link @click="drawer=!drawer">{{drawer?'▾':'▸'}}　运行日志</el-button><span>{{logs.at(-1)}}</span><div><el-button link @click="logs=[]">清空日志</el-button><el-button link type="primary" :disabled="!logs.length" @click="save(logsText)">导出日志</el-button></div></div><pre v-if="drawer">{{logs.slice().reverse().join('\n')}}</pre></section>
</article></main>
</template>

