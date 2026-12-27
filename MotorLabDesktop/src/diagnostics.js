export const initial={missed:0,expected:0,invalid:0,added:0,event:''}
export function diagnose(r,prev,s){
 const fast=r.gap>=8&&r.gap<=12
 const dt=prev?r.ms-prev.ms:0, reasons=[]
 if(dt>300) reasons.push('读取间隔 '+dt+' ms')
 if(r.seq!=null){
   const delta=prev?.seq==null?1:(r.seq-prev.seq)>>>0
   if(delta>0 && delta<=Math.ceil(dt/(fast?8:15))+2){
     r.missed=delta-1
     s.expected+=delta
     s.missed+=r.missed
   }
 }
 r.degrees=r.angle*360/262144
 if(!r.valid){
   r.held=(r.state===0||r.state===3)&&r.rpm>0&&(fast||r.gap>=23&&r.gap<=32)
   s.invalid++
   reasons.push(({0:'收集角度中',3:'转速待确认',4:'编码器通信异常'})[r.state]||
      (!fast&&(r.gap<23||r.gap>32)?'采样间隔异常':'转速无效'))
 }
 if(prev && r.errors>prev.errors){
   const n=r.errors-prev.errors
   s.added+=n
   reasons.push('期间通信错误 +'+n)
 }
 if(r.held) reasons.push('短时估算')
 r.reason=reasons.join(' · ')
 if(r.reason && r.reason!==prev?.reason){
   s.event=(r.ms/1000).toFixed(3)+' s  '+r.reason
   return s.event
 }
}
export function diagnosticOption(rows,end,span,factor,dark){
 const ink=dark?'#cad6e1':'#445570',edge=dark?'#303944':'#e5ebf4'
 const data=[[],[],[]],events=[],lookup=new Map()
 rows.forEach((r,i)=>{
   const p=rows[i-1]
   lookup.set(r.ms,r)
   if(p && r.ms-p.ms>300)data.forEach(a=>a.push([r.ms-1,null]))
   else if(p && Math.abs(r.degrees-p.degrees)>180)data[2].push([r.ms-.5,null])
   data[0].push([r.ms,r.raw!=null&&r.valid?r.raw*factor:null])
   data[1].push([r.ms,r.valid?r.rpm*factor:null])
   data[2].push([r.ms,r.degrees])
   if(r.reason)events.push([r.ms,0])
 })
 const names=['滤波前 RPM','滤波后 RPM','编码器角度 °']
 const fmt=n=>n==null?'—':n.toFixed(2)
 return {animation:false,textStyle:{fontFamily:'MiSans'},color:[dark?'#ffb444':'#c27705',dark?'#40a9fa':'#2165eb',dark?'#41d6ae':'#008b78','#f45959'],
 legend:{top:0,textStyle:{color:ink}},axisPointer:{link:[{xAxisIndex:'all'}]},
 tooltip:{trigger:'axis',confine:true,renderMode:'richText',backgroundColor:dark?'#1b2129':'#fff',borderColor:edge,textStyle:{color:ink},
 formatter:items=>{
   const r=lookup.get(items[0]?.value[0])
   if(!r)return ''
   return [(r.ms/1000).toFixed(3)+' s', '滤波前 / 后  '+fmt(r.raw==null?null:r.raw*factor)+' / '+fmt(r.valid?r.rpm*factor:null)+' RPM',
   '角度 '+fmt(r.degrees)+'° · '+r.angle+' 计数','采样间隔 '+r.gap+' ms · 漏读 '+(r.missed??'—')+' 帧',r.reason].filter(Boolean).join('\n')
 }},
 grid:[{left:62,right:34,top:40,bottom:'49%'},{left:62,right:34,top:'59%',bottom:33}],
 xAxis:[0,1].map(i=>({gridIndex:i,type:'value',min:end-span,max:end,interval:span/4,axisLine:{show:false,onZero:false},axisTick:{show:false},axisLabel:{show:!!i,color:ink,formatter:v=>(v-end)/1000+' s'},splitLine:{show:false}})),
 yAxis:[0,1].map(i=>({gridIndex:i,type:'value',min:0,max:i?360:undefined,splitNumber:3,axisLabel:{color:ink,formatter:i?'{value}°':'{value}'},splitLine:{lineStyle:{color:edge}}})),
 series:[...data.map((a,i)=>({name:names[i],type:'line',xAxisIndex:+(i===2),yAxisIndex:+(i===2),data:a,showSymbol:i===2,symbol:'circle',symbolSize:3,lineStyle:{width:i?1.6:3,opacity:i?1:.65}})),
 {name:'异常',type:'scatter',data:events,symbol:'triangle',symbolSize:10,clip:false,z:6}]}
}
