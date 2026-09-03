import { useEffect, useState } from "react";
import { validatePaperSetup } from "./preflight.js";

const roles = ["演示操作员", "设备工程师", "维护管理员"];
const patterns = [
  { id: "star", name: "五角星", size: "420 × 400 mm", duration: "2 分 40 秒", recipe: "演示", asset: "/assets/star-trajectory.png" },
  { id: "lotus", name: "莲花", size: "500 × 500 mm", duration: "3 分 10 秒", recipe: "精细", asset: "/assets/gear-trajectory.png" },
  { id: "spiral", name: "旋涡", size: "460 × 460 mm", duration: "2 分 55 秒", recipe: "演示", asset: "/assets/star-trajectory.png" },
  { id: "heart", name: "爱心", size: "460 × 420 mm", duration: "2 分 48 秒", recipe: "演示", asset: "/assets/gear-trajectory.png" },
  { id: "snowflake", name: "雪花", size: "520 × 520 mm", duration: "3 分 25 秒", recipe: "精细", asset: "/assets/star-trajectory.png" },
];
const axes = ["X", "A", "B"];
const laserOutputs = Array.from({ length: 8 }, (_, index) => `输出 ${index}`);
const statusItems = [
  ["控制器已连接", "ECI3428 在线"],
  ["X / A / B 坐标", "有效"],
  ["伺服零点", "已标定"],
  ["激光控制", "输出 0 · 关闭"],
  ["运动缓冲区", "可用 512 项"],
];

const axisStatusData = {
  X: { coordinate: "+124.86", unit: "mm", softLimit: "-500.00 ~ +500.00 mm", motion: "停止", motionType: "没有运动", commandSpeed: "0.00 mm/s", feedbackSpeed: "0.00 mm/s", axisState: "正常", homeState: "已完成", datumInput: "IN 0 · OFF", forwardInput: "IN 1 · OFF", reverseInput: "IN 2 · OFF", alarmInput: "IN 3 · OFF" },
  A: { coordinate: "+2.14", unit: "°", softLimit: "-90.00 ~ +90.00°", motion: "停止", motionType: "没有运动", commandSpeed: "0.00 °/s", feedbackSpeed: "0.00 °/s", axisState: "正常", homeState: "已完成", datumInput: "IN 4 · OFF", forwardInput: "IN 5 · OFF", reverseInput: "IN 6 · OFF", alarmInput: "IN 7 · OFF" },
  B: { coordinate: "-1.02", unit: "°", softLimit: "-60.00 ~ +60.00°", motion: "停止", motionType: "没有运动", commandSpeed: "0.00 °/s", feedbackSpeed: "0.00 °/s", axisState: "正常", homeState: "已完成", datumInput: "IN 8 · OFF", forwardInput: "IN 9 · OFF", reverseInput: "IN 10 · OFF", alarmInput: "IN 11 · OFF" },
};

const defaultAxisSettings = {
  X: { type: "EtherCAT", units: "1000.00", speed: "100.00", accel: "1000.00", decel: "1000.00", sramp: "0.00", fastDecel: "1000000.00", datumIn: "0", forwardIn: "1", reverseIn: "2", alarmIn: "3" },
  A: { type: "EtherCAT", units: "10000.00", speed: "30.00", accel: "300.00", decel: "300.00", sramp: "0.00", fastDecel: "3000.00", datumIn: "4", forwardIn: "5", reverseIn: "6", alarmIn: "7" },
  B: { type: "EtherCAT", units: "10000.00", speed: "30.00", accel: "300.00", decel: "300.00", sramp: "0.00", fastDecel: "3000.00", datumIn: "8", forwardIn: "9", reverseIn: "10", alarmIn: "11" },
};

function StatusBand({ jobState }) {
  return (
    <div className="status-band" aria-label="设备状态">
      {[...statusItems, ["作业状态", jobState]].map(([title, value]) => (
        <div className="status-token" key={title}>
          <span className="status-dot" aria-hidden="true" />
          <span><b>{title}</b><small>{value}</small></span>
        </div>
      ))}
    </div>
  );
}

function Topbar({ role, setRole }) {
  return (
    <header className="topbar">
      <div className="brand"><span className="brand-mark">三</span><span>三轴云台激光绘图</span></div>
      <nav className="role-switch" aria-label="角色切换">
        {roles.map((item) => <button key={item} className={role === item ? "active" : ""} onClick={() => setRole(item)}>{item}</button>)}
      </nav>
      <div className="connection"><span className="status-dot" />设备已连接</div>
    </header>
  );
}

function StopNotice({ onStop, message }) {
  return (
    <div className="stop-area">
      <p>软件停止依赖通信与控制器执行，不能替代急停或安全停止。</p>
      <button className="stop-button" onClick={onStop}>软件停止（非急停）</button>
      {message && <span className="toast">{message}</span>}
    </div>
  );
}

function Operator({ setMessage, paperDistance, setPaperDistance, jobState, setJobState }) {
  const [selectedId, setSelectedId] = useState(patterns[0].id);
  const [patternSource, setPatternSource] = useState("内置图案");
  const [importedFile, setImportedFile] = useState("");
  const [step, setStep] = useState(1);
  const [paper, setPaper] = useState({ w: "800.00", h: "600.00", xc: "0.00", dz: "0.00" });
  const [checking, setChecking] = useState(false);
  const [running, setRunning] = useState(false);
  const [precheckIssues, setPrecheckIssues] = useState([]);
  const selectedPattern = patterns.find((pattern) => pattern.id === selectedId) ?? patterns[0];
  const invalidatePrecheck = () => {
    setChecking(false);
    setPrecheckIssues([]);
    if (!running) setJobState("待预检");
  };
  const update = (field) => (event) => { setPaper({ ...paper, [field]: event.target.value }); setStep(Math.max(step, 2)); invalidatePrecheck(); };
  const updatePaperDistance = (event) => { setPaperDistance(event.target.value); setStep(Math.max(step, 2)); invalidatePrecheck(); };
  const precheck = () => {
    const errors = validatePaperSetup(paperDistance, paper);
    setPrecheckIssues(errors);
    setStep(3);
    if (errors.length) {
      setChecking(false);
      setJobState("预检未通过");
      setMessage(`预检未通过：${errors[0]}`);
      return;
    }
    setChecking(true);
    setJobState("预检通过");
    setMessage("预检通过：可以开始本次演示");
  };
  const importPattern = (event) => {
    const file = event.target.files?.[0];
    if (!file) return;
    setImportedFile(file.name);
    setSelectedId("custom");
    invalidatePrecheck();
    setMessage(`${patternSource}已选择：${file.name}（前端模拟）`);
  };
  const selectedName = selectedId === "custom" ? importedFile.replace(/\.[^.]+$/, "") : selectedPattern.name;
  const selectedAsset = selectedId === "custom" ? "/assets/gear-trajectory.png" : selectedPattern.asset;
  useEffect(() => {
    if (jobState === "已停止" || jobState === "已完成") setRunning(false);
  }, [jobState]);

  return (
    <main className="app-shell">
      <div className="stepper" aria-label="演示流程">
        {["选择图案", "纸面设置", "预检并开始"].map((label, index) => <div className={step >= index + 1 ? "step active" : "step"} key={label}><i>{index + 1}</i><strong>{label}</strong></div>)}
      </div>
      <section className="operator-grid">
        <aside className="pattern-sidebar">
          <h2>图案来源</h2>
          <div className="pattern-source-tabs" aria-label="图案来源">
            {["内置图案", "自定义图案"].map((source) => <button key={source} className={patternSource === source ? "selected" : ""} onClick={() => { setPatternSource(source); setImportedFile(""); }}>{source}</button>)}
          </div>
          {patternSource === "内置图案" ? <>
            <div className="filter-list"><button className="selected">全部</button><button>几何图形</button><button>徽标图案</button><button>装饰图案</button></div>
            <div className="pattern-list">{patterns.map((item) => <button className={selectedId === item.id ? "pattern-card selected" : "pattern-card"} key={item.id} onClick={() => { setSelectedId(item.id); invalidatePrecheck(); }}><img src={item.asset} alt="" /><span>{item.name}</span><small>{item.size} · {item.duration}</small><small>推荐：{item.recipe}</small>{selectedId === item.id && <em>已选</em>}</button>)}</div>
          </> : <div className="import-panel">
            <strong>导入 CAD 图</strong>
            <p>选择 DXF 或 DWG 图纸文件创建自定义图案。</p>
            <label className="import-button">
              选择 CAD 文件
              <input type="file" accept=".dxf,.dwg" onChange={importPattern} />
            </label>
            <span className="import-status">{importedFile || "尚未选择文件"}</span>
          </div>}
        </aside>
        <section className="drawing-stage">
          <div className="stage-title"><span>当前图形：<b>{selectedName || "尚未选择"}</b></span><small>{selectedId === "custom" ? "自定义图案 · 演示配方" : `${selectedPattern.size} · 推荐${selectedPattern.recipe}配方`}</small></div>
          <div className="canvas"><img src={selectedAsset} alt={`${selectedName || "CAD 图"}绘制轨迹预览`} /></div>
          <div className="legend"><span><b className="line solid" />绘制轨迹</span><span><b className="line dashed" />空移轨迹</span><span>预计 {selectedId === "custom" ? "待规划" : selectedPattern.duration}</span></div>
        </section>
        <aside className="paper-panel">
          <h2>纸面设置</h2><p>请确认感光纸端正、正对设备基准方向。</p>
          <label>纸面距离 <input inputMode="decimal" value={paperDistance} onChange={updatePaperDistance} /><small>mm</small></label>
          <div className="two-fields"><label>W（宽度）<input value={paper.w} onChange={update("w")} /><small>mm</small></label><label>H（高度）<input value={paper.h} onChange={update("h")} /><small>mm</small></label></div>
          <label>Xc（中心 X）<input value={paper.xc} onChange={update("xc")} /><small>mm</small></label>
          <label>ΔZ（上下偏移）<input value={paper.dz} onChange={update("dz")} /><small>mm</small></label>
          {!checking ? <><button className="primary" onClick={precheck}>进入预检</button>{precheckIssues.length > 0 && <div className="precheck failed" role="alert">{precheckIssues.map((issue) => <span key={issue}><b>修正</b>{issue}</span>)}</div>}</> : <><div className="precheck">{[...statusItems, ["纸面与打印区域", "参数有效"]].map(([title, value]) => <span key={title}><b>通过</b>{title}：{value}</span>)}</div><button className="primary" disabled={running} onClick={() => { setRunning(true); setJobState("运行中"); setMessage("演示已开始（前端模拟）"); }}>{running ? "演示运行中（模拟）" : "开始本次演示"}</button>{running && <button className="secondary-action" onClick={() => { setRunning(false); setJobState("已完成"); setMessage("演示已完成，TTL 已关闭（前端模拟）"); }}>完成模拟演示</button>}</>}
          <button className="engineer-link" onClick={() => setMessage("工程设置仅在设备工程师角色下开放")}>工程设置</button>
        </aside>
      </section>
    </main>
  );
}

function AxisStatus() {
  const [axis, setAxis] = useState("X");
  const current = axisStatusData[axis];
  return (
    <div className="axis-status-panel">
      <div className="table-head axis-status"><span>轴</span><span>坐标</span><span>运动状态</span><span>轴状态</span><span>回零状态</span></div>
      {axes.map((item) => {
        const row = axisStatusData[item];
        return <button className={`table-row axis-status ${axis === item ? "selected" : ""}`} onClick={() => setAxis(item)} key={item}><span>{item}</span><span>{row.coordinate} {row.unit}</span><span>{row.motion}</span><strong>{row.axisState}</strong><span>{row.homeState}</span></button>;
      })}
      <div className="axis-detail">
        <div className="axis-detail-title"><div><span>当前轴</span><strong>{axis}</strong></div><p>本页只显示伺服上报值。</p></div>
        <div className="metric-grid">
          <div><span>运动类型</span><strong>{current.motionType}</strong></div>
          <div><span>命令速度</span><strong>{current.commandSpeed}</strong></div>
          <div><span>反馈速度</span><strong>{current.feedbackSpeed}</strong></div>
          <div><span>软限位范围</span><strong>{current.softLimit}</strong></div>
        </div>
        <div className="input-state-grid">
          {[['原点输入', current.datumInput], ['正限位输入', current.forwardInput], ['负限位输入', current.reverseInput], ['报警输入', current.alarmInput]].map(([label, value]) => <div key={label}><span className="io-dot" /> <b>{label}</b><small>{value}</small></div>)}
        </div>
      </div>
    </div>
  );
}

function AxisSettings({ setMessage }) {
  const [axis, setAxis] = useState("X");
  const [settings, setSettings] = useState(defaultAxisSettings);
  const [activeLevel, setActiveLevel] = useState("低电平有效");
  const current = settings[axis];
  const update = (field) => (event) => setSettings({ ...settings, [axis]: { ...current, [field]: event.target.value } });
  return (
    <div className="axis-settings-panel">
      <div className="section-intro"><p>按轴配置运动与输入参数，当前仅保存到前端模拟状态。</p></div>
      <div className="axis-picker" aria-label="选择设置轴">{axes.map((item) => <button className={axis === item ? "selected" : ""} onClick={() => setAxis(item)} key={item}>{item} 轴</button>)}</div>
      <div className="settings-groups">
        <section>
          <h3>运动参数</h3>
          <div className="settings-grid">
            <label>伺服类型<input value={current.type} readOnly /></label>
            <label>脉冲当量<input value={current.units} onChange={update("units")} /><small>pulse/{currentAxisUnit(axis)}</small></label>
            <label>轴速度<input value={current.speed} onChange={update("speed")} /><small>{currentAxisUnit(axis)}/s</small></label>
            <label>轴加速度<input value={current.accel} onChange={update("accel")} /><small>{currentAxisUnit(axis)}/s²</small></label>
            <label>轴减速度<input value={current.decel} onChange={update("decel")} /><small>{currentAxisUnit(axis)}/s²</small></label>
            <label>S 曲线时间<input value={current.sramp} onChange={update("sramp")} /><small>ms</small></label>
            <label>快减减速度<input value={current.fastDecel} onChange={update("fastDecel")} /><small>{currentAxisUnit(axis)}/s²</small></label>
          </div>
        </section>
        <section>
          <h3>输入映射</h3>
          <div className="settings-grid input-mapping">
            <label>原点 IN<input value={current.datumIn} onChange={update("datumIn")} /></label>
            <label>正硬限位 IN<input value={current.forwardIn} onChange={update("forwardIn")} /></label>
            <label>负硬限位 IN<input value={current.reverseIn} onChange={update("reverseIn")} /></label>
            <label>报警 IN<input value={current.alarmIn} onChange={update("alarmIn")} /></label>
            <label>输入有效状态<select value={activeLevel} onChange={(event) => setActiveLevel(event.target.value)}><option>低电平有效</option><option>高电平有效</option></select></label>
          </div>
        </section>
      </div>
      <div className="panel-actions"><button onClick={() => setMessage(`${axis} 轴参数已读取（前端模拟）`)}>重新读取</button><button className="primary" onClick={() => setMessage(`${axis} 轴参数已应用（前端模拟）`)}>应用当前轴设置</button></div>
    </div>
  );
}

function currentAxisUnit(axis) {
  return axis === "X" ? "mm" : "°";
}

function ServoHome({ setMessage }) {
  const [axis, setAxis] = useState("X");
  const [mode, setMode] = useState("4");
  const [highSpeed, setHighSpeed] = useState("100.00");
  const [lowSpeed, setLowSpeed] = useState("10.00");
  const [zeroValues, setZeroValues] = useState({ X: "0.00", A: "0.00", B: "0.00" });
  const [homeStates, setHomeStates] = useState({ X: "待命", A: "待命", B: "待命" });
  const state = homeStates[axis];
  const status = axisStatusData[axis];
  const zeroValue = zeroValues[axis];
  const setAxisState = (value) => setHomeStates({ ...homeStates, [axis]: value });
  const startHome = () => { setAxisState("回零中"); setMessage(`${axis} 轴伺服回零已启动（前端模拟）`); };
  const stopHome = () => { setAxisState("已停止"); setMessage(`${axis} 轴回零已停止（前端模拟）`); };
  const finishHome = () => { setAxisState("已完成"); setMessage(`${axis} 轴伺服回零完成，零点值 ${zeroValue}（前端模拟）`); };
  return (
    <div className="home-panel">
      <div className="home-callout"><b>伺服本身回零</b><p>零点值作为伺服回零参数设置；程序只下发指令并读取结果，不做坐标转换。</p></div>
      <div className="axis-picker" aria-label="选择回零轴">{axes.map((item) => <button className={axis === item ? "selected" : ""} onClick={() => setAxis(item)} key={item}>{item} 轴</button>)}</div>
      <div className="home-layout">
        <div className="home-settings">
          <label>回零模式<select value={mode} onChange={(event) => setMode(event.target.value)}><option value="4">模式 4（设备配置）</option><option value="3">模式 3（设备配置）</option><option value="1">模式 1（设备配置）</option></select></label>
          <label>回零高速<input value={highSpeed} onChange={(event) => setHighSpeed(event.target.value)} /><small>{currentAxisUnit(axis)}/s</small></label>
          <label>回零低速<input value={lowSpeed} onChange={(event) => setLowSpeed(event.target.value)} /><small>{currentAxisUnit(axis)}/s</small></label>
          <label>零点值<input value={zeroValue} onChange={(event) => setZeroValues({ ...zeroValues, [axis]: event.target.value })} /><small>{currentAxisUnit(axis)}</small></label>
        </div>
        <div className="home-status-card">
          <div className="home-state"><span className={state === "回零中" ? "home-state-dot running" : "home-state-dot"} /><div><small>{axis} 轴回零状态</small><strong>{state}</strong></div></div>
          <dl><dt>坐标</dt><dd>{state === "已完成" ? `${zeroValue} ${status.unit}` : `${status.coordinate} ${status.unit}`}</dd><dt>原点输入</dt><dd>{status.datumInput}</dd><dt>正 / 负限位</dt><dd>{status.forwardInput} / {status.reverseInput}</dd><dt>报警输入</dt><dd>{status.alarmInput}</dd></dl>
        </div>
      </div>
      <div className="home-actions"><button className="primary" onClick={startHome}>开始伺服回零</button><button onClick={stopHome}>停止回零</button><button onClick={() => setMessage(`${axis} 轴伺服报警清除已请求（前端模拟）`)}>清除伺服报警</button>{state === "回零中" && <button className="simulate-complete" onClick={finishHome}>模拟回零完成</button>}</div>
    </div>
  );
}

function ManualAction({ setMessage }) {
  const [axis, setAxis] = useState("X");
  const [speed, setSpeed] = useState("5.00");
  const [maxDistance, setMaxDistance] = useState("20.00");
  const jog = (direction) => setMessage(`${axis} 轴 JOG${direction} 按住运行（前端模拟）`);
  const stopJog = () => setMessage(`${axis} 轴点动已停止（前端模拟）`);
  return (
    <div className="zero-panel">
      <div className="section-intro"><p>选择轴并设置点动速度和最大距离；按住 JOG− / JOG+ 运行，松开即停止。</p></div>
      <div className="zero-layout">
        <div>
          <div className="axis-picker" aria-label="选择点动轴">{axes.map((item) => <button className={axis === item ? "selected" : ""} onClick={() => setAxis(item)} key={item}>{item} 轴</button>)}</div>
          <div className="jog-settings">
            <label>点动速度<input value={speed} onChange={(event) => setSpeed(event.target.value)} /><small>{axis === "X" ? "mm/s" : "°/s"}</small></label>
            <label>点动最大距离<input value={maxDistance} onChange={(event) => setMaxDistance(event.target.value)} /><small>{axis === "X" ? "mm" : "°"}</small></label>
          </div>
        </div>
        <div>
          <div className="jog-controls">
            <button onPointerDown={() => jog("−")} onPointerUp={stopJog} onPointerLeave={stopJog}>JOG−</button>
            <div><span>当前轴</span><strong>{axis}</strong><small>按住点动，松开即停</small></div>
            <button onPointerDown={() => jog("+")} onPointerUp={stopJog} onPointerLeave={stopJog}>JOG+</button>
          </div>
        </div>
      </div>
    </div>
  );
}

function SoftLimits({ setMessage }) {
  const [limits, setLimits] = useState({ X: ["-500.00", "500.00"], A: ["-90.00", "90.00"], B: ["-60.00", "60.00"] });
  const update = (axis, index, value) => setLimits({ ...limits, [axis]: limits[axis].map((item, itemIndex) => itemIndex === index ? value : item) });
  return (
    <div className="limit-panel">
      <p>软限位直接使用伺服坐标，不做额外坐标转换。保存前请确认零点已经按机械刻度标定。</p>
      <div className="limit-head"><span>轴</span><span>负向软限位</span><span>正向软限位</span><span>单位</span></div>
      {axes.map((axis) => <div className="limit-row" key={axis}><strong>{axis}</strong><input value={limits[axis][0]} onChange={(event) => update(axis, 0, event.target.value)} /><input value={limits[axis][1]} onChange={(event) => update(axis, 1, event.target.value)} /><span>{axis === "X" ? "mm" : "°"}</span></div>)}
      <button className="primary" onClick={() => setMessage("软限位已保存（前端模拟）")}>保存软限位</button>
    </div>
  );
}

const initialDhParameters = [
  { joint: "关节 1（X）", a: "0.00", alpha: "0.00", d: "320.00", theta: "0.00" },
  { joint: "关节 2（A）", a: "185.00", alpha: "90.00", d: "0.00", theta: "0.00" },
  { joint: "关节 3（B）", a: "145.00", alpha: "0.00", d: "0.00", theta: "0.00" },
];

function MechanismCalibration({ setMessage, paperDistance, setPaperDistance }) {
  const [dhParameters, setDhParameters] = useState(initialDhParameters);
  const [referenceDistance, setReferenceDistance] = useState("1000.00");
  const correction = Number(referenceDistance) + Number(paperDistance);
  const correctionValue = Number.isFinite(correction) ? `${correction >= 0 ? "+" : ""}${correction.toFixed(2)}` : "—";
  const updateDh = (rowIndex, field, value) => setDhParameters(dhParameters.map((row, index) => index === rowIndex ? { ...row, [field]: value } : row));
  return (
    <div className="mechanism-panel">
      <div className="section-intro"><p>设置机构的 DH 结构参数，并根据基准距离修正纸面距离。当前仅保存到前端模拟状态。</p></div>
      <div className="calibration-layout">
        <section className="calibration-card">
          <h3>DH 结构参数</h3>
          <div className="dh-row dh-head"><span>关节 / 轴</span><span>a（mm）</span><span>α（°）</span><span>d（mm）</span><span>θ₀（°）</span></div>
          {dhParameters.map((row, rowIndex) => <div className="dh-row" key={row.joint}>
            <strong>{row.joint}</strong>
            {["a", "alpha", "d", "theta"].map((field) => <input key={field} aria-label={`${row.joint} ${field}`} value={row[field]} onChange={(event) => updateDh(rowIndex, field, event.target.value)} />)}
          </div>)}
        </section>
        <section className="calibration-card">
          <h3>纸面距离修正</h3>
          <p>修正量 = 基准纸面距离 + 实测纸面距离。</p>
          <div className="paper-correction">
            <label>基准纸面距离<input value={referenceDistance} onChange={(event) => setReferenceDistance(event.target.value)} /><small>mm</small></label>
            <label>实测纸面距离<input value={paperDistance} onChange={(event) => setPaperDistance(event.target.value)} /><small>mm</small></label>
            <label>距离修正量<input value={correctionValue} readOnly /><small>mm</small></label>
          </div>
        </section>
      </div>
      <div className="panel-actions"><button onClick={() => { setDhParameters(initialDhParameters); setReferenceDistance("1000.00"); setPaperDistance("1000.00"); setMessage("机构标定参数已重新读取（前端模拟）"); }}>重新读取</button><button className="primary" onClick={() => setMessage(`机构标定已应用，纸面距离修正 ${correctionValue} mm（前端模拟）`)}>应用机构标定</button></div>
    </div>
  );
}

function Recipe({ setMessage }) {
  return <div className="recipe-grid"><label>当前配方<select><option>演示（批准）</option><option>精细（批准）</option><option>快速（批准）</option></select></label><label>绘制速度<input defaultValue="120" /><small>mm/s</small></label><label>小线段容差<input defaultValue="0.20" /><small>mm</small></label><button className="primary" onClick={() => setMessage("配方变更仅作前端演示，未写入设备")}>保存演示配方</button></div>;
}

function LaserControl({ setMessage }) {
  const [output, setOutput] = useState("输出 0");
  const [activeLevel, setActiveLevel] = useState("高电平有效");
  const [enabled, setEnabled] = useState(false);
  return (
    <div className="laser-panel">
      <p>指定控制激光开关的数字输出通道。此处只验证界面，不会向控制器写入。</p>
      <div className="laser-form">
        <label>激光输出通道<select value={output} onChange={(event) => setOutput(event.target.value)}>{laserOutputs.map((item) => <option key={item}>{item}</option>)}</select></label>
        <label>有效电平<select value={activeLevel} onChange={(event) => setActiveLevel(event.target.value)}><option>高电平有效</option><option>低电平有效</option></select></label>
      </div>
      <div className="laser-state"><span className={enabled ? "laser-indicator enabled" : "laser-indicator"} /><div><b>激光输出状态</b><strong>{enabled ? "已打开（模拟）" : "已关闭"}</strong><small>{output} · {activeLevel}</small></div><button onClick={() => { setEnabled(!enabled); setMessage(`激光${!enabled ? "打开" : "关闭"}（前端模拟）`); }}>{enabled ? "模拟关闭" : "模拟打开"}</button></div>
      <button className="primary" onClick={() => setMessage(`${output} 已设为激光控制通道（前端模拟）`)}>保存激光控制设置</button>
    </div>
  );
}

function Engineer({ setMessage, paperDistance, setPaperDistance }) {
  const [tab, setTab] = useState("轴状态");
  const tabs = ["轴状态", "轴设置", "伺服回零", "手动动作", "软限位", "机构标定", "工艺配方", "激光控制"];
  return (
    <main className="workspace">
      <div className="workspace-heading"><div><span>设备工程师</span><h1>设备与轴调试</h1><p>伺服完成回零并直接提供坐标，程序不做坐标转换。</p></div><button className="primary compact" onClick={() => setMessage("已读取控制器状态（前端模拟）")}>读取设备状态</button></div>
      <div className="workspace-tabs">{tabs.map((item) => <button className={tab === item ? "selected" : ""} onClick={() => setTab(item)} key={item}>{item}</button>)}</div>
      <section className="engineer-grid">
        <div className="data-table"><h2>{tab}</h2>{tab === "轴状态" && <AxisStatus />}{tab === "轴设置" && <AxisSettings setMessage={setMessage} />}{tab === "伺服回零" && <ServoHome setMessage={setMessage} />}{tab === "手动动作" && <ManualAction setMessage={setMessage} />}{tab === "软限位" && <SoftLimits setMessage={setMessage} />}{tab === "机构标定" && <MechanismCalibration setMessage={setMessage} paperDistance={paperDistance} setPaperDistance={setPaperDistance} />}{tab === "工艺配方" && <Recipe setMessage={setMessage} />}{tab === "激光控制" && <LaserControl setMessage={setMessage} />}</div>
        <aside className="engineering-note"><h2>受控操作提示</h2><ul><li>回零由伺服本身完成，程序只下发指令并读取结果。</li><li>程序直接使用伺服坐标，不做坐标转换。</li><li>轴参数修改需先读取，再按单轴应用。</li><li>完成伺服回零和手动动作检查后再设置软限位。</li><li>软件停止不等同于急停。</li></ul><button onClick={() => setMessage("已生成演示诊断摘要")}>查看诊断摘要</button></aside>
      </section>
    </main>
  );
}

function Administrator({ setMessage }) {
  const [logView, setLogView] = useState("运行记录");
  return (
    <main className="workspace">
      <div className="workspace-heading"><div><span>维护管理员</span><h1>维护与诊断</h1><p>用于追溯设备状态、兼容性和运行记录，不介入日常演示。</p></div><button className="primary compact" onClick={() => setMessage("诊断包已准备好（前端模拟）")}>导出诊断包</button></div>
      <section className="admin-grid">
        <aside className="admin-menu">{["运行记录", "控制器信息", "通信统计", "配置备份"].map((item) => <button className={logView === item ? "selected" : ""} key={item} onClick={() => setLogView(item)}>{item}</button>)}</aside>
        <div className="admin-content"><h2>{logView}</h2>{logView === "运行记录" && <div className="record-list">{[["14:26:08", "综合演示", "完成", "2 分 40 秒"], ["14:19:42", "精密网格", "完成", "1 分 55 秒"], ["14:11:05", "设备自检", "通过", "—"]].map((row) => <div key={row[0]}><time>{row[0]}</time><span>{row[1]}</span><b>{row[2]}</b><span>{row[3]}</span><button onClick={() => setMessage(`已打开 ${row[1]} 的演示记录`)}>详情</button></div>)}</div>}{logView === "控制器信息" && <dl className="detail-list"><dt>控制器</dt><dd>ECI3428</dd><dt>固件</dt><dd>已验证版本（演示数据）</dd><dt>运动缓冲</dt><dd>512 项</dd><dt>轴</dt><dd>X / A / B</dd><dt>激光控制</dt><dd>输出 0，关闭，读回正常</dd></dl>}{logView === "通信统计" && <div className="communication"><strong>当前链路稳定</strong><span>最后心跳：刚刚</span><span>演示数据包：1,248</span><span>重连次数：0</span><button onClick={() => setMessage("已执行通信自检（前端模拟）")}>执行通信自检</button></div>}{logView === "配置备份" && <div className="backup"><p>配置备份中不包含密码或真实控制器地址。本页面仅为前端演示。</p><button className="primary" onClick={() => setMessage("配置快照已创建（前端模拟）")}>创建配置快照</button></div>}</div>
        <aside className="audit-summary"><h2>本机健康度</h2><div><b>驱动 / DLL</b><span>兼容</span></div><div><b>配置版本</b><span>V0.1</span></div><div><b>最近备份</b><span>今天 09:10</span></div><p>系统仅显示可核验状态；通信失联时会显示“状态未知”。</p></aside>
      </section>
    </main>
  );
}

export function App() {
  const [role, setRole] = useState("演示操作员");
  const [message, setMessage] = useState("");
  const [paperDistance, setPaperDistance] = useState("1000.00");
  const [jobState, setJobState] = useState("就绪");
  useEffect(() => {
    if (!message) return undefined;
    const timer = window.setTimeout(() => setMessage(""), 2800);
    return () => window.clearTimeout(timer);
  }, [message]);
  const stopJob = () => {
    setJobState("已停止");
    setMessage("已请求软件停止，模拟 TTL 已关闭且运动缓冲已清空（未连接真实设备）");
  };
  return <><Topbar role={role} setRole={setRole} /><StatusBand jobState={jobState} />{role === "演示操作员" ? <Operator setMessage={setMessage} paperDistance={paperDistance} setPaperDistance={setPaperDistance} jobState={jobState} setJobState={setJobState} /> : role === "设备工程师" ? <Engineer setMessage={setMessage} paperDistance={paperDistance} setPaperDistance={setPaperDistance} /> : <Administrator setMessage={setMessage} />}<StopNotice onStop={stopJob} message={message} /></>;
}
