// 对离线样稿执行定向回放。浏览器绘制和实际 PLC 扫描分别验收。
import {readFileSync} from "node:fs";
import {strict as assert} from "node:assert";
import {test} from "node:test";
import vm from "node:vm";

const script=readFileSync(new URL("../../TestFixtures/HmiPreview/process.js", import.meta.url),"utf8");

// 隔离每条用例的输入、实例延时和事件，使用正常液位作为共同起点。
function fixture(){
    const sandbox=vm.createContext({document:{querySelector:()=>null}});
    return vm.runInContext(script+"\nscenario(0); ({values,scan,channels,alarms,scenario,historyData})",sandbox);
}

// 依据语言用例 V04 核对两个延时实例各自的起始扫描。
test("Scan_AlternatingLevels_MatchesFiveScans",()=>{
    const {values,scan}=fixture();
    const cases=[[95,90,0,0],[95,9,0,0],[95,9,1,0],[10,9,0,1],[10,90,0,0]];
    for(const [D0,D1,a,b] of cases){
        Object.assign(values,{D0,D1});
        scan();
        assert.equal(values.Y0,Boolean(a));
        assert.equal(values.Y1,Boolean(b));
    }
});

// 限值相等时不得报警，短暂回到范围内必须重新计时。
test("Scan_InterruptedLimit_RestartsTimer",()=>{
    const {values,scan,channels}=fixture();
    for(const n of [91,91,90,91,91,10,9,9]){
        values.D0=n;
        scan();
        assert.equal(values["tankA.Alarm"],false);
    }
    scan();
    assert.equal(channels[0].elapsed,20);
    assert.equal(values.Y0,true);
});

// 共用总允许与并联请求，避免错误地将 X1 与 A 罐一一对应。
test("Scan_AllGateCombinations_SharesRequests",()=>{
    const {values,scan,scenario}=fixture();
    scenario(4);
    for(let bits=0;bits<8;bits++){
        Object.assign(values,{X0:!!(bits&1),X1:!!(bits&2),X2:!!(bits&4)});
        scan();
        const enabled=[3,5,7].includes(bits);
        assert.equal(values["tankA.Alarm"],true);
        assert.equal(values["tankB.Alarm"],true);
        assert.equal(values.Y0,enabled);
        assert.equal(values.Y1,enabled);
    }
});

// 总允许切换只影响输出，事件保留报警本身的发生和恢复。
test("Scenario_GateSwitch_KeepsAlarmEvent",()=>{
    const {scenario,values,alarms}=fixture();
    scenario(1);
    const first=alarms[0];
    assert.ok(first.on && !values.Y0);
    scenario(2);
    assert.ok(values.Y0);
    assert.equal(alarms[0],first);
    scenario(0);
    assert.equal(alarms[0].on,false);
    assert.equal(alarms[1],first);
});

// 演示反复切换不能无限增加内存。
test("Sample_RepeatedChanges_LimitsHistory",()=>{
    const {scenario,historyData,alarms}=fixture();
    for(let n=0;n<100;n++) scenario(n%2);
    assert.equal(alarms.length,60);
    assert.equal(historyData.D0.length,151);
    assert.equal(historyData.D1.length,151);
});
