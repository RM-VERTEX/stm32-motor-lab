import assert from 'node:assert/strict'
import * as echarts from 'echarts'
import {initial,diagnose,diagnosticOption} from './src/diagnostics.js'
const stats={...initial}
const records=[
 {ms:0,seq:4294967295,angle:262140},
 {ms:25,seq:0,angle:4},
 {ms:75,seq:2,angle:300,valid:false,state:3},
 {ms:475,seq:17,angle:324,errors:1}
].map(r=>({valid:true,errors:0,gap:25,rpm:425,raw:427,...r}))
records.forEach((r,i)=>diagnose(r,records[i-1],stats))
assert.equal(stats.invalid,1)
assert.equal(stats.added,1)
assert.equal(stats.missed,15)
assert.equal(records[1].reason,'')
assert.match(records[2].reason,/待确认/)
assert.match(records[3].reason,/400 ms/)
const chart=echarts.init(null,null,{renderer:'svg',ssr:true,width:850,height:350})
for(const dark of [false,true]){
 const option=diagnosticOption(records,475,10000,1,dark)
 assert.equal(option.series[0].data[2][1],null)
 assert.equal(option.series[2].data[1][1],null)
 assert.equal(option.series[3].data.length,2)
 chart.setOption(option,{replaceMerge:['series']})
 assert.match(chart.renderToSVGString(),/滤波前/)
}
chart.dispose()
console.log('PASS: counter rollover, angle wrap, invalid RPM, gap, communication errors, both chart themes')
