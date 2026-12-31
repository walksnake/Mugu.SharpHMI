"use strict";
// 样稿按双罐工程的固定步长推进，计时与页面刷新分离，便于复现 20 ms 延时。
const values = {D0: 95, D1: 50, X0: false, X1: true, X2: false};
const pointNames = {
    D0:"A 罐液位", D1:"B 罐液位", X0:"总允许", X1:"请求 1", X2:"请求 2",
    "tankA.Alarm":"A 罐报警", "tankB.Alarm":"B 罐报警", Y0:"A 罐输出", Y1:"B 罐输出"
};
const historyData = {D0:[], D1:[]};
const alarms = [];
const channels = [{},{}];
const $ = (query, root=document) => root.querySelector(query);
const $$ = (query, root=document) => [...root.querySelectorAll(query)];
const letters = ["A", "B"];
let cycle = 0;
let lost = false;
let playback = 0;
let active = !document.querySelector("#studio");
let origin = Date.now() - 30000;

// 清单及标签作为文本处理，避免编辑内容改变画面结构。
function escapeText(text){
    return String(text).replaceAll("&","&amp;").replaceAll("<","&lt;").replaceAll(">","&gt;").replaceAll('"',"&quot;");
}

// 事件时间固定在发生的模拟扫描，切换页面不改变时间。
function clockText(ms){
    return new Date(ms).toTimeString().slice(0,8);
}

// 区分越限和回到正常范围，记录仅保留当前页内最近的 60 条。
function recordAlarm(i, on, input){
    const state = input>90 ? "高液位报警" : "低液位报警";
    if(on) channels[i].reason=state;
    alarms.unshift({i, on, time:clockText(origin+cycle*10), input, reason:channels[i].reason});
    if(alarms.length>60) alarms.pop();
}

// TON 从首次越限的扫描开始计时，previous 取前一扫的越限结果。
function delayedAlarm(i, enabled){
    const key="tank"+letters[i]+".Alarm";
    const input=values["D"+i], c=channels[i];
    const abnormal=input<10 || input>90;
    if(!abnormal || !c.previous) c.start=cycle;
    c.elapsed=Math.min((cycle-c.start)*10,20);
    const alarm=Boolean(abnormal && c.previous && c.elapsed>=20);
    if(alarm!==Boolean(values[key])) recordAlarm(i,alarm,input);
    c.previous=abnormal;
    values[key]=alarm;
    values["Y"+i]=alarm && enabled;
}

// 两路请求并联，公共允许同时作用于 Y0 和 Y1。
function scan(){
    values.enabled=values.X0 && (values.X1 || values.X2);
    delayedAlarm(0,values.enabled);
    delayedAlarm(1,values.enabled);
    if(cycle%20===0) sample();
    cycle++;
}

// 按画面的 200 ms 采样间隔保留最近 30 秒。
function sample(){
    for(const key of ["D0","D1"]){
        const trace=historyData[key];
        trace.push(values[key]);
        if(trace.length>151) trace.shift();
    }
}

// 离线演示的历史样本由预设的液位变化生成，经过相同的报警判定。
function seed(){
    for(let n=0;n<=3000;n++){
        const t=n/100;
        values.D0=t<27? Math.min(95,Math.round(33+2.24*t+4*Math.sin(t*.48)+2*Math.sin(t*1.3))) : 95;
        values.D1=t<28? Math.round(51+6*Math.sin(t*.38)+3*Math.cos(t*.96)+4*Math.sin(t*.16)) : 50;
        scan();
    }
}
seed();

// 常用场景只修改输入，所有输出由扫描计算。
const scenarios=[
    {name:"两罐正常",D0:64,D1:50,X0:true,X1:true,X2:false},
    {name:"总允许关闭",D0:95,D1:50,X0:false,X1:true,X2:false},
    {name:"A 罐高报警",D0:95,D1:50,X0:true,X1:true,X2:false},
    {name:"B 罐低报警",D0:64,D1:6,X0:true,X1:false,X2:true},
    {name:"双罐报警",D0:95,D1:6,X0:true,X1:false,X2:true}
];

// 离线时保留旧数据，恢复后重新取样，不弹出积压的控制动作。
function scenario(number){
    if(lost) return;
    const {name,...inputs}=scenarios[number];
    Object.assign(values,inputs);
    for(let i=0;i<3;i++) scan();
}

// 以固定时间段平缓改变输入，现场动作均由仿真条件推导。
function animateInputs(){
    const t=performance.now()-playback;
    const ramp=(start,duration)=>Math.min(1,Math.max(0,(t-start)/duration));
    values.D0=Math.round(55+40*ramp(800,2500)-32*ramp(9600,1900));
    values.D1=Math.round(50-44*ramp(6100,1800)+44*ramp(11400,1700));
    values.X0=t>=5050;
    if(t>=14000) playback=0;
}
