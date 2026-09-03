import { useEffect, useMemo, useState } from "react";

const roles = ["演示操作员", "设备工程师", "维护管理员"];
const patterns = ["五角星", "莲花", "旋涡", "爱心", "雪花"];
const axes = ["X", "A", "B"];
const laserOutputs = Array.from({ length: 8 }, (_, index) => `输出 ${index}`);
const statusItems = [
  ["控制器已连接", "ECI3428 在线"],
  ["X / A / B 坐标", "有效"],
  ["伺服零点", "已标定"],
  ["激光控制", "输出 0 · 关闭"],
  ["运动缓冲区", "可用 512 项"],
];

function StatusBand() {
  return (
    <div className="status-band" aria-label="设备状态">
      {statusItems.map(([title, value]) => (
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

function Operator({ setMessage }) {
  const [selected, setSelected] = useState(patterns[0]);
  const [step, setStep] = useState(1);
  const [paper, setPaper] = useState({ dmeas: "1000.00", w: "800.00", h: "600.00", xc: "0.00", dv: "0.00" });
  const [checking, setChecking] = useState(false);
  const [running, setRunning] = useState(false);
  const calculatedDistance = useMemo(() => Number(paper.dmeas || 0).toFixed(2), [paper.dmeas]);
  const update = (field) => (event) => { setPaper({ ...paper, [field]: event.target.value }); setStep(Math.max(step, 2)); };
  const precheck = () => { setChecking(true); setStep(3); setMessage("预检通过：可以开始本次演示"); };

  return (
    <main className="app-shell">
      <div className="stepper" aria-label="演示流程">
        {["选择图案", "纸面设置", "预检并开始"].map((label, index) => <div className={step >= index + 1 ? "step active" : "step"} key={label}><i>{index + 1}</i><strong>{label}</strong></div>)}
      </div>
      <section className="operator-grid">
        <aside className="pattern-sidebar">
          <h2>内置图案</h2>
          <div className="filter-list"><button className="selected">全部</button><button>几何图形</button><button>徽标图案</button><button>装饰图案</button></div>
          <div className="pattern-list">{patterns.map((item) => <button className={selected === item ? "pattern-card selected" : "pattern-card"} key={item} onClick={() => setSelected(item)}><img src="/assets/star-trajectory.png" alt="" /><span>{item}</span>{selected === item && <em>已选</em>}</button>)}</div>
        </aside>
        <section className="drawing-stage">
          <div className="stage-title"><span>当前图形：<b>{selected}</b></span><span className="axis-note">纸面坐标 U / V（mm）</span></div>
          <div className="canvas"><img src="/assets/star-trajectory.png" alt={`${selected} 绘制轨迹预览`} /></div>
          <div className="legend"><span><b className="line solid" />绘制轨迹</span><span><b className="line dashed" />空移轨迹</span><span>预计 2 分 40 秒</span></div>
        </section>
        <aside className="paper-panel">
          <h2>纸面设置</h2><p>请确认感光纸端正、正对设备基准方向。</p>
          <label>Dmeas <input inputMode="decimal" value={paper.dmeas} onChange={update("dmeas")} /><small>mm</small></label>
          <label>D（计算值）<input value={calculatedDistance} readOnly /><small>mm</small></label>
          <div className="two-fields"><label>W（宽度）<input value={paper.w} onChange={update("w")} /><small>mm</small></label><label>H（高度）<input value={paper.h} onChange={update("h")} /><small>mm</small></label></div>
          <label>Xc（中心 X）<input value={paper.xc} onChange={update("xc")} /><small>mm</small></label>
          <label>ΔV（上下偏移）<input value={paper.dv} onChange={update("dv")} /><small>mm</small></label>
          {!checking ? <button className="primary" onClick={precheck}>进入预检</button> : <><div className="precheck">{statusItems.map(([title, value]) => <span key={title}><b>通过</b>{title}：{value}</span>)}</div><button className="primary" onClick={() => { setRunning(true); setMessage("演示已开始（前端模拟）"); }}>{running ? "演示运行中（模拟）" : "开始本次演示"}</button></>}
          <button className="engineer-link" onClick={() => setMessage("工程设置仅在设备工程师角色下开放")}>工程设置</button>
        </aside>
      </section>
    </main>
  );
}

function AxisStatus() {
  const rows = [
    ["X", "+124.86 mm", "-500.00 ~ +500.00 mm", "已标定"],
    ["A", "+2.14°", "-90.00 ~ +90.00°", "已标定"],
    ["B", "-1.02°", "-60.00 ~ +60.00°", "已标定"],
  ];
  return <><div className="table-head axis-status"><span>轴</span><span>坐标</span><span>软限位</span><span>伺服零点</span><span>伺服状态</span></div>{rows.map((row) => <div className="table-row axis-status" key={row[0]}>{row.map((cell) => <span key={cell}>{cell}</span>)}<strong>无报警</strong></div>)}</>;
}

function ManualZero({ setMessage }) {
  const [axis, setAxis] = useState("X");
  const [speed, setSpeed] = useState("5.00");
  const [maxDistance, setMaxDistance] = useState("20.00");
  const [zeroValue, setZeroValue] = useState("0.00");
  const [saved, setSaved] = useState(false);
  const jog = (direction) => setMessage(`${axis} 轴 JOG${direction} 按住运行（前端模拟）`);
  const stopJog = () => setMessage(`${axis} 轴点动已停止（前端模拟）`);
  return (
    <div className="zero-panel">
      <div className="section-intro"><p>先选择轴，使用 JOG− / JOG+ 对齐机械刻度，再把当前位置标定为设定的零点值。</p></div>
      <div className="zero-layout">
        <div>
          <div className="axis-picker" aria-label="选择点动轴">{axes.map((item) => <button className={axis === item ? "selected" : ""} onClick={() => setAxis(item)} key={item}>{item} 轴</button>)}</div>
          <div className="jog-settings">
            <label>点动速度<input value={speed} onChange={(event) => setSpeed(event.target.value)} /><small>{axis === "X" ? "mm/s" : "°/s"}</small></label>
            <label>点动最大距离<input value={maxDistance} onChange={(event) => setMaxDistance(event.target.value)} /><small>{axis === "X" ? "mm" : "°"}</small></label>
            <label>零点值<input value={zeroValue} onChange={(event) => setZeroValue(event.target.value)} /><small>{axis === "X" ? "mm" : "°"}</small></label>
          </div>
        </div>
        <div>
          <div className="jog-controls">
            <button onPointerDown={() => jog("−")} onPointerUp={stopJog} onPointerLeave={stopJog}>JOG−</button>
            <div><span>当前轴</span><strong>{axis}</strong><small>按住点动，松开即停</small></div>
            <button onPointerDown={() => jog("+")} onPointerUp={stopJog} onPointerLeave={stopJog}>JOG+</button>
          </div>
          <button className="primary" onClick={() => { setSaved(true); setMessage(`${axis} 轴已标定为 ${zeroValue}（前端模拟）`); }}>刻度对齐，标定为设定零点</button>
          {saved && <span className="success-copy">{axis} 轴零点值：{zeroValue} · 已保存到伺服参数模拟状态</span>}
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

function Recipe({ setMessage }) {
  return <div className="recipe-grid"><label>当前配方<select><option>演示（批准）</option><option>精细（批准）</option><option>快速（批准）</option></select></label><label>绘制速度<input defaultValue="120" /><small>mm/s</small></label><label>小线段容差<input defaultValue="0.20" /><small>mm</small></label><label>激光开关延时<input defaultValue="0" /><small>ms</small></label><button className="primary" onClick={() => setMessage("配方变更仅作前端演示，未写入设备")}>保存演示配方</button></div>;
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

function Engineer({ setMessage }) {
  const [tab, setTab] = useState("轴状态");
  const tabs = ["轴状态", "手动标零", "软限位", "工艺配方", "激光控制"];
  return (
    <main className="workspace">
      <div className="workspace-heading"><div><span>设备工程师</span><h1>设备与轴调试</h1><p>伺服完成回零并直接提供坐标，程序不做坐标转换。</p></div><button className="primary compact" onClick={() => setMessage("已读取控制器状态（前端模拟）")}>读取设备状态</button></div>
      <div className="workspace-tabs">{tabs.map((item) => <button className={tab === item ? "selected" : ""} onClick={() => setTab(item)} key={item}>{item}</button>)}</div>
      <section className="engineer-grid">
        <div className="data-table"><h2>{tab}</h2>{tab === "轴状态" && <AxisStatus />}{tab === "手动标零" && <ManualZero setMessage={setMessage} />}{tab === "软限位" && <SoftLimits setMessage={setMessage} />}{tab === "工艺配方" && <Recipe setMessage={setMessage} />}{tab === "激光控制" && <LaserControl setMessage={setMessage} />}</div>
        <aside className="engineering-note"><h2>受控操作提示</h2><ul><li>回零由伺服本身完成。</li><li>程序直接使用伺服坐标，不做坐标转换。</li><li>手动标零后再设置软限位。</li><li>软件停止不等同于急停。</li></ul><button onClick={() => setMessage("已生成演示诊断摘要")}>查看诊断摘要</button></aside>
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
  useEffect(() => {
    if (!message) return undefined;
    const timer = window.setTimeout(() => setMessage(""), 2800);
    return () => window.clearTimeout(timer);
  }, [message]);
  return <><Topbar role={role} setRole={setRole} /><StatusBand />{role === "演示操作员" ? <Operator setMessage={setMessage} /> : role === "设备工程师" ? <Engineer setMessage={setMessage} /> : <Administrator setMessage={setMessage} />}<StopNotice onStop={() => setMessage("已请求软件停止（前端模拟，未连接真实设备）")} message={message} /></>;
}
