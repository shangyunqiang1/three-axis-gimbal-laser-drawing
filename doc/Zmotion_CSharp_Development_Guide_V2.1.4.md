# Zmotion PC 函数库 C# 开发指南

> 基于《Zmotion PC 函数库编程手册 V2.1.4》整理  
> 面向：Windows C# 上位机 / 工控机软件开发  
> 文档定位：把 700+ 页综合手册压缩为一份“C# 开发时真正需要查的工程文档”  
> 注意：API 名称、参数含义和行为以厂家 V2.1.4 手册及随库提供的 `zmcaux.cs` 为最终依据。

---

## 1. 开发模型

Zmotion 控制器支持 PC 直接在线控制。Windows 端通过厂家 DLL 与控制器通信，C# 项目通过厂家提供的 `zmcaux.cs` 调用 PC 函数库。

典型结构：

```text
C# 上位机
  │
  ├─ zmcaux.cs          C# 封装
  ├─ zauxdll.dll        辅助函数库
  └─ zmotion.dll        通讯/底层动态库
  │
Ethernet / 其他连接
  │
Zmotion 控制器
  │
  ├─ 脉冲轴
  ├─ EtherCAT / RTEX 总线轴
  ├─ 本地/扩展 IO
  └─ 控制器内部 RTBasic 程序
```

手册强调的一点是：控制器本身可以并行运行程序，因此复杂的实时逻辑不一定全部放在 PC 端。PC 更适合负责参数管理、轨迹下发、配方、状态显示、数据记录等工作。

---

## 2. C# 工程准备

### 2.1 手册给出的 C# 项目组成

厂家 C# 示例使用 Windows Forms，工程中需要：

```text
YourProject/
├─ zmcaux.cs
├─ Form1.cs / Program.cs / ...
└─ bin/Debug/
   ├─ zauxdll.dll
   └─ zmotion.dll
```

在代码中加入：

```csharp
using cszmcaux;
```

手册截图中的控制器连接句柄使用 `IntPtr` 保存。

> **重要**
>
> 手册正文主要讲 API 功能，C# 的 P/Invoke 具体参数形式已经封装在厂家 `zmcaux.cs` 中。  
> 因此开发时不要根据 C/C++ 原型自行猜测 `ref/out/IntPtr` 的写法，应直接以你手头版本的 `zmcaux.cs` 为准。

### 2.2 DLL 部署原则

运行程序时，`zauxdll.dll` 和 `zmotion.dll` 必须能够被程序加载。最直接的方式是放在可执行文件目录。

如果程序出现以下错误，首先检查 DLL：

- 程序启动时报找不到 DLL；
- DLL 位数与进程不一致；
- `zmcaux.cs` 与 DLL 版本不匹配；
- 发布目录漏掉 DLL。

手册没有给出所有 .NET 版本和 CPU 平台的兼容矩阵，因此项目的 x86/x64 设置应以厂家当前配套库为准。

---

## 3. 控制器连接

### 3.1 常用连接 API

| API | 用途 |
|---|---|
| `ZAux_OpenEth` | 以太网连接控制器 |
| `ZAux_OpenCom` | 串口连接控制器 |
| `ZAux_OpenPci` | PCI 控制卡连接 |
| `ZAux_Close` | 关闭连接 |
| `ZAux_SearchEth` | 搜索当前网段控制器 |
| `ZAux_SearchEthlist` | 搜索当前网段控制器 IP |
| `ZAux_SetIp` | 设置控制器 IP |
| `ZAux_FastOpen` | MotionRT7 连接 |
| `ZAux_GetLocalRTState` | 获取本地 RT 状态 |
| `ZAux_LocalRTManage` | 启动/停止 RT |

通常的 C# 上位机优先使用 Ethernet。

### 3.2 IP 地址

手册中的典型地址：

```text
实物控制器默认 IP：192.168.0.11
RTSys 仿真器 IP：  127.0.0.1
```

连接实物控制器时，PC 与控制器应在同一网段。

### 3.3 推荐连接流程

```text
程序启动
  ↓
读取配置文件中的控制器 IP
  ↓
ZAux_OpenEth
  ↓
检查返回值
  ↓
读取控制器信息 / 轴状态
  ↓
初始化应用层
  ↓
开始状态刷新和运动控制
```

退出程序时：

```text
停止应用层定时器/轮询
  ↓
必要时确认轴状态
  ↓
ZAux_Close
  ↓
清空连接句柄
```

### 3.4 返回值统一处理

PC 函数库普遍采用：

```text
返回 0     → 成功
返回非 0   → 失败，查错误码
```

C# 项目建议统一封装：

```csharp
private static void CheckZmotion(int ret, string api)
{
    if (ret != 0)
        throw new InvalidOperationException(
            $"{api} 执行失败，Zmotion error = {ret}");
}
```

然后所有关键指令都统一检查，不要出现大量“调用了 API 但完全忽略返回值”的代码。

常见错误码示例：

| 错误码 | 含义 |
|---:|---|
| 212 | 状态错误，例如非暂停状态调用 Resume |
| 215 | 缓冲长度不足，例如命令字符串过长 |
| 217 | 控制器不支持或禁止的功能 |
| 218 | 调用参数错误 |
| 260 | 硬件错误 |
| 268 | 以太网硬件错误 |
| 282 | 不支持的功能 |

---

## 4. 轴参数与坐标概念

### 4.1 最重要的参数

| 参数 | 含义 |
|---|---|
| `ATYPE` | 轴类型 |
| `UNITS` | 脉冲当量 |
| `SPEED` | 运行速度 |
| `ACCEL` | 加速度 |
| `DECEL` | 减速度 |
| `FASTDEC` | 快速停止减速度 |
| `LSPEED` | 起始速度 |
| `SRAMP` | S 曲线时间 |
| `CREEP` | 回零爬行速度 |
| `DPOS` | 控制器规划/命令位置 |
| `MPOS` | 编码器反馈位置 |
| `FE` | 随动误差 |
| `IDLE` | 运动状态 |
| `AXISSTATUS` | 轴状态 |
| `MERGE` | 连续插补开关 |

### 4.2 常用 API

```text
ZAux_Direct_SetAtype / GetAtype
ZAux_Direct_SetUnits / GetUnits
ZAux_Direct_SetSpeed / GetSpeed
ZAux_Direct_SetAccel / GetAccel
ZAux_Direct_SetDecel / GetDecel
ZAux_Direct_SetLspeed / GetLspeed
ZAux_Direct_SetSramp / GetSramp
ZAux_Direct_SetDpos / GetDpos
ZAux_Direct_SetMpos / GetMpos
ZAux_Direct_GetFe
ZAux_Direct_SetParam / GetParam
ZAux_Direct_GetAllAxisPara
ZAux_Direct_GetAllAxisInfo
```

### 4.3 UNITS 的理解

手册给出的关系可以理解为：

```text
控制器输出脉冲数 ≈ 运动量 × UNITS
```

因此 C# 上位机应尽量使用“工程单位”表达位置，例如 mm、°，不要在业务层到处直接计算脉冲。

例如：

```text
UNITS = 1000 pulse/mm
MOVE 10 mm
→ 控制器规划约 10000 pulse
```

具体单位取决于实际机械和参数定义。

### 4.4 DPOS 与 MPOS

```text
DPOS = 指令规划位置
MPOS = 编码器反馈位置
FE   = DPOS 与实际反馈之间的随动误差相关量
```

上位机监控页面建议至少显示：

```text
DPOS
MPOS
MSPEED
IDLE
AXISSTATUS
FE
```

---

## 5. 推荐的轴初始化顺序

下面是根据手册示例整理的通用顺序，不代表所有机械都必须使用同一数值：

```text
1. SetAtype
2. SetUnits
3. SetSpeed
4. SetAccel
5. SetDecel
6. SetFastDec（建议）
7. SetSramp（需要 S 曲线时）
8. 配置原点 / 正负限位 / 报警输入
9. 配置软件限位
10. 检查 AXISSTATUS
11. 执行回零
12. 允许自动运动
```

手册示例中常见参数组合为：

```text
ATYPE = 1
UNITS = 100
SPEED = 200 units/s
ACCEL = 2000 units/s²
DECEL = 2000 units/s²
SRAMP = 200 ms
```

这些只是例程数值，实际项目必须按电机、丝杆、减速机、机械惯量和工艺速度重新计算。

---

## 6. 单轴运动

### 6.1 API

| API | 含义 |
|---|---|
| `ZAux_Direct_Single_Move` | 单轴相对位置运动 |
| `ZAux_Direct_Single_MoveAbs` | 单轴绝对位置运动 |
| `ZAux_Direct_Single_Vmove` | 单轴连续运动 |
| `ZAux_Direct_Single_Cancel` | 停止单轴运动 |
| `ZAux_Direct_SetJogSpeed` | 设置 JOG 速度 |
| `ZAux_Direct_SetFwdJog` | 映射正向 JOG 输入 |
| `ZAux_Direct_SetRevJog` | 映射反向 JOG 输入 |

### 6.2 相对与绝对运动

```text
Single_Move(axis, distance)
```

表示相对当前位置再移动 `distance`。

```text
Single_MoveAbs(axis, position)
```

表示移动到绝对坐标 `position`。

### 6.3 连续运动

```text
Single_Vmove(axis,  1)  → 正向持续运动
Single_Vmove(axis, -1)  → 负向持续运动
```

手册说明：如果前一个 VMOVE 尚未停止，再发送新的 VMOVE 可以直接替换原 VMOVE 并改变方向，不必先 CANCEL。

### 6.4 等待运动完成

不要用固定 `Thread.Sleep(5000)` 判断“肯定完成”。

推荐逻辑：

```text
发送运动
  ↓
循环读取 IDLE
  ↓
IDLE 表示停止
  ↓
再执行下一工步
```

如果是 WinForms/WPF，不能在 UI 线程里死循环轮询，应由后台任务/定时器刷新，再将状态更新到 UI。

> 上述 UI 线程组织方式属于工程化建议，不是厂家手册规定。

---

## 7. 运动缓冲

Zmotion 的运动控制不是简单“一条指令结束后 PC 再发下一条”。控制器具有运动缓冲机制，可提前缓存后续运动和同步动作。

### 7.1 常用状态 API

| API | 用途 |
|---|---|
| `ZAux_Direct_GetLoaded` | 判断除当前运动外是否还有缓冲运动 |
| `ZAux_Direct_GetMovesBuffered` | 获取缓冲运动数量 |
| `ZAux_Direct_GetEndMove` | 获取当前运动最终位置 |
| `ZAux_Direct_GetEndMoveBuffer` | 获取当前 + 缓冲运动的最终位置 |
| `ZAux_Direct_GetRemain` | 当前运动剩余距离 |
| `ZAux_Direct_GetVectorBuffered` | 当前及缓冲运动总剩余距离 |
| `ZAux_Direct_GetMoveCurmark` | 当前 MOVE_MARK |
| `ZAux_Direct_SetMovemark` | 设置运动标号 |

`ZAux_Direct_GetLoaded` 的状态含义：

```text
-1 → 没有剩余运动缓冲
 0 → 仍有剩余运动缓冲
```

**注意：GetLoaded 不能判断轴是否已经停止。**  
判断轴停止应使用 `IDLE`。

### 7.2 缓冲同步动作

运动缓冲内还可以插入：

```text
ZAux_Direct_MoveOp
ZAux_Direct_MoveOp2
ZAux_Direct_MoveOpMulti
ZAux_Direct_MoveAout
ZAux_Direct_MovePwm
ZAux_Direct_MoveDelay
ZAux_Direct_MoveWait
ZAux_Direct_MoveTask
ZAux_Direct_MovePara
ZAux_Direct_MoveSynmove
ZAux_Direct_MoveASynmove
```

这类功能适合：

- 运动到特定轨迹段同步开吸盘；
- 同步触发相机；
- 延迟一定时间输出；
- 在运动队列中修改参数；
- 轨迹运行到某段时触发另一根轴。

相比由 PC 轮询位置再输出 IO，放到控制器运动缓冲中的同步动作更贴近运动轨迹执行。

---

## 8. 回零

### 8.1 API

```text
ZAux_Direct_Single_Datum
ZAux_BusCmd_Datum
ZAux_Direct_UserDatum
ZAux_Direct_SetCreep / GetCreep
ZAux_Direct_SetDatumIn
ZAux_Direct_SetHomeWait / GetHomeWait
ZAux_Direct_GetHomeStatus
ZAux_Direct_GetHomeStatus2
ZAux_BusCmd_SetDatumOffpos / GetDatumOffpos
```

其中：

- `ZAux_Direct_Single_Datum`：控制器方式回零；
- `ZAux_BusCmd_Datum`：总线驱动器回零；
- `CREEP`：回零反向/爬行速度；
- `DATUM_IN`：原点输入；
- `HOMEWAIT`：回零反找等待时间。

### 8.2 回零流程

```text
设置 ATYPE / UNITS
  ↓
设置 SPEED / ACCEL / DECEL
  ↓
设置 CREEP
  ↓
设置 DATUM_IN
  ↓
必要时设置输入反转 INVERT_IN
  ↓
设置 HOMEWAIT
  ↓
Single_Datum
  ↓
循环读取 HomeStatus
  ↓
成功后进入 Ready
```

`ZAux_Direct_GetHomeStatus2`：

```text
0 → 回零异常
1 → 回零成功
2 → 回零中
```

### 8.3 一个重要故障点

手册常见问题指出：如果轴开始时就在原点附近，可能出现减速后又检测不到原点，随后一直慢速反找。手册建议这种情况下可尝试将回零时 `LSPEED` 设置为 0，使回零过程留出减速距离。

---

## 9. 多轴直线、圆弧与连续插补

### 9.1 常用插补 API

```text
ZAux_Direct_Move               多轴相对直线插补
ZAux_Direct_MoveSp             相对直线插补 SP
ZAux_Direct_MoveAbs            多轴绝对直线插补
ZAux_Direct_MoveAbsSp          绝对直线插补 SP

ZAux_Direct_MoveCirc           相对圆心圆弧
ZAux_Direct_MoveCircSp         相对圆心圆弧 SP
ZAux_Direct_MoveCircAbs        绝对圆心圆弧
ZAux_Direct_MoveCircAbsSp      绝对圆心圆弧 SP

ZAux_Direct_MoveCirc2          相对三点圆弧
ZAux_Direct_MoveCirc2Abs       绝对三点圆弧
ZAux_Direct_MoveCirc2Sp        相对三点圆弧 SP
ZAux_Direct_MoveCirc2AbsSp     绝对三点圆弧 SP
```

手册还提供螺旋、椭圆、空间圆弧、渐开线等更多插补函数，普通 XY/XYZ 设备先掌握直线和圆弧即可。

### 9.2 主轴概念

插补轴列表中的**第一根轴是主轴 BASE 轴**。

非 SP 插补中，主轴的速度/加减速参数起主要作用。

例如：

```text
axisList = [0, 1]
```

则轴 0 是该条插补的主轴。

### 9.3 连续插补 MERGE

连续轨迹通常需要：

```text
ZAux_Direct_SetMerge(handle, 主轴, 1)
```

手册明确指出，MERGE 应设置在插补轴列表的第一根主轴上。

如果连续插补看起来无效，重点检查：

1. `MERGE` 是否设置在正确 BASE 轴；
2. 小线段是否太短，PC 下发速度是否低于控制器实际消耗速度；
3. 速度/加减速度是否合理；
4. 运动缓冲是否被及时填充。

### 9.4 SP 运动

带 `Sp` 后缀的运动允许把速度参数随该段运动一起放入缓冲。

主要参数：

```text
ZAux_Direct_SetForceSpeed
ZAux_Direct_SetStartMoveSpeed
ZAux_Direct_SetEndMoveSpeed
```

因此：

```text
普通 MOVE：
SPEED 是较全局的轴速度参数，可动态修改

SP MOVE：
该运动段使用自己的起始/运行/结束速度，并随轨迹一起进入缓冲
```

对于大量离散线段绘图、轨迹加工等应用，SP 运动非常值得重点研究。

---

## 10. 暂停、恢复和停止

### 10.1 API

```text
ZAux_Direct_MovePause
ZAux_Direct_MoveResume
ZAux_Direct_Rapidstop
ZAux_Direct_CancelAxisList
ZAux_Direct_Single_Cancel
```

### 10.2 FASTDEC

停止运动时非常重要的参数是：

```text
FASTDEC
```

手册指出：

- 停止时会使用快速减速度；
- 如果未设置 FASTDEC，则可能使用 DECEL；
- 使用停止功能时必须合理设置 `DECEL` 或 `FASTDEC`；
- 不存在数学意义上的“零时间立即停止”。

### 10.3 Cancel 的缓冲行为

手册常见问题特别提醒：

```text
普通 Cancel
→ 可能只取消当前运动，缓冲的运动仍存在

Cancel 模式 2
→ 当前运动和缓冲运动一起取消
```

因此自动设备的“停止当前动作”和“清空整个运动队列”应设计成两个不同概念。

### 10.4 Rapidstop

`ZAux_Direct_Rapidstop` 会停止所有轴。

在重新启动动作前，建议先确认 `IDLE`、轴状态、限位和报警条件已经恢复。

---

## 11. 限位、报警与基础安全状态

### 11.1 软件限位

```text
ZAux_Direct_SetFsLimit / GetFsLimit
ZAux_Direct_SetRsLimit / GetRsLimit
```

分别对应正向和负向软件限位。

### 11.2 硬件限位

```text
ZAux_Direct_SetFwdIn / GetFwdIn
ZAux_Direct_SetRevIn / GetRevIn
```

将控制器输入映射为正限位和负限位。

### 11.3 轴报警

```text
ZAux_Direct_SetAlmIn / GetAlmIn
```

将某个输入映射为轴报警信号。

### 11.4 输入电平

如果：

```text
调用运动指令但轴完全不动
```

手册建议优先检查：

- 是否处于正/负限位；
- 是否存在报警输入；
- 限位/报警电平是否反了；
- `INVERT_IN` 是否需要配置；
- `ATYPE` 是否正确。

> 本章 API 是运动控制器的软件状态与输入映射机制。  
> 它不能替代设备级安全设计、安全 PLC、安全继电器、STO 等功能安全回路。

---

## 12. 数字 IO、模拟量与 PWM

### 12.1 数字 IO

```text
ZAux_Direct_GetIn
ZAux_Direct_SetOp
ZAux_Direct_GetOp
ZAux_Direct_GetInMulti
ZAux_Direct_SetOutMulti
ZAux_Direct_GetOutMulti
ZAux_Direct_SetInvertIn
ZAux_Direct_GetInvertIn
ZAux_GetModbusIn
ZAux_GetModbusOut
```

最典型操作：

```text
读取 IN0  → GetIn
读取 OUT0 → GetOp
设置 OUT0 → SetOp
```

### 12.2 批量 IO

`ZAux_GetModbusIn` / `ZAux_GetModbusOut` 可批量读取多个 IO，返回值按位存储，每个 `uint8` 对应 8 个状态位。

注意：手册说明 Modbus 方式获取的是**反转前的原始状态**。如果使用过 `INVERT_IN`，批量 Modbus 读取与普通 `IN` 读取的逻辑状态可能不同。

### 12.3 模拟量

```text
ZAux_Direct_GetAD
ZAux_Direct_SetDA
ZAux_Direct_GetDA
```

### 12.4 PWM

```text
ZAux_Direct_SetPwmFreq
ZAux_Direct_GetPwmFreq
ZAux_Direct_SetPwmDuty
ZAux_Direct_GetPwmDuty
ZAux_Direct_MovePwm
```

`MovePwm` 可把 PWM 修改动作加入运动缓冲。

---

## 13. VR、TABLE、Modbus 和 Flash

### 13.1 VR

```text
ZAux_Direct_SetVrf
ZAux_Direct_GetVrf
ZAux_Direct_GetVrInt
```

手册说明：

- ZMC、XPLC 系列的 VR 可用于掉电保存；
- ECI 系列虽然存在 VR 寄存器，但不具备同等的掉电保存能力；
- 机器关键参数建议使用 Flash。

因此不要简单把“VR 一定掉电保存”写死在跨型号应用里，应按具体控制器型号确认。

### 13.2 TABLE

```text
ZAux_Direct_SetTable
ZAux_Direct_GetTable
ZAux_Direct_SetTableDouble
ZAux_Direct_GetTableDouble
```

TABLE 是控制器内部的大数组：

```text
优点：适合大批轨迹/算法数据
缺点：掉电不保存
```

### 13.3 Modbus 寄存器

```text
ZAux_Modbus_Set0x / Get0x
ZAux_Modbus_Set4x / Get4x
ZAux_Modbus_Set4x_Long / Get4x_Long
ZAux_Modbus_Set4x_String / Get4x_String
ZAux_Modbus_Set4x_Float / Get4x_Float
```

### 13.4 Flash

如果数据必须掉电保存且 VR 不合适，可以使用 Flash 读写函数。

手册明确提醒：**Flash 不要频繁写入，有写入次数限制。**

因此建议：

```text
实时变量       → RAM / TABLE
频繁交互参数   → PC 内存 / 控制器 RAM
需要掉电保存   → VR（支持的型号）
关键配置       → Flash，但减少写入频率
```

---

## 14. EtherCAT 总线开发

### 14.1 常用初始化 API

```text
ZAux_BusCmd_GetNodeNum
ZAux_BusCmd_GetNodeInfo
ZAux_BusCmd_GetNodeStatus
ZAux_BusCmd_DriveClear

ZAux_BusCmd_InitBus
ZAux_BusCmd_GetInitStatus

ZAux_Direct_SetAxisEnable
ZAux_Direct_GetAxisEnable
ZAux_Direct_GetBusAxisEnable

ZAux_Direct_SetErrormask
ZAux_Direct_GetErrormask
```

### 14.2 EtherCAT 初始化逻辑

手册描述的典型流程：

```text
扫描 EtherCAT 节点
  ↓
建立/预设置 PDO 映射
  ↓
启动总线
  ↓
INIT
  ↓
PRE-OP
  ↓
SAFE-OP
  ↓
OP
  ↓
使能轴
```

典型 PDO 映射示例：

```text
0x607A → 目标位置
0x6064 → 反馈位置
```

### 14.3 节点状态

`ZAux_BusCmd_GetNodeStatus` 返回状态按 bit 判断，手册说明包括：

```text
bit0：节点是否存在
bit1：通讯状态错误
bit2：节点状态错误
```

### 14.4 SDO

```text
ZAux_BusCmd_SDOWrite
ZAux_BusCmd_SDORead
ZAux_BusCmd_SDOWrite2
ZAux_BusCmd_SDORead2
ZAux_BusCmd_SDOReadAxis
ZAux_BusCmd_SDOWriteAxis
```

SDO 是 Mailbox 非周期通讯：

- 适合参数配置、对象字典读写；
- 响应需要时间；
- 不适合作为高频实时数据刷新方式。

手册示例：

```text
0x6041 → 状态字
0x6060 → 控制模式
```

### 14.5 PDO

```text
ZAux_BusCmd_NodePdoWrite
ZAux_BusCmd_NodePdoRead
ZAux_BusCmd_NodePdoWriteFloat
ZAux_BusCmd_NodePdoReadFloat
```

手册特别说明：

- 这些 Node PDO API 主要用于“非轴、非 IO”设备；
- 轴和 IO 的 PDO 已可通过轴参数/IO API 访问，不应再用该接口重复访问。

---

## 15. DirectCommand 与 Execute

ZAux 辅助库本质上对很多 RTBasic 命令进行了封装。如果遇到函数库没有直接封装的命令，可以使用：

```text
ZAux_DirectCommand
ZAux_Execute
```

### 15.1 DirectCommand

特点：

```text
速度较直接
适合单变量 / 数组 / 参数类命令
参数必须是具体值
不能使用表达式作为参数
```

### 15.2 Execute

特点：

```text
支持更多命令
支持表达式
相对慢一些
```

### 15.3 使用边界

手册明确指出，并不是所有 RTBasic 指令都适合从 PC 命令通道直接执行。

例如：

```text
WAIT
CAN
```

等部分指令受到限制，因为可能阻塞 PC 命令通道；PC 命令也不能直接定义变量数组。

因此大型项目建议：

```text
常规运动/IO/状态
→ 优先使用现成 ZAux API

少量未封装命令
→ DirectCommand / Execute

复杂实时流程
→ 考虑放在控制器 RTBasic 中运行
```

---

## 16. 状态刷新：轮询与自动上报

### 16.1 不建议无节制轮询

如果上位机周期读取：

```text
DPOS
MPOS
MSPEED
AXISSTATUS
IDLE
IN
OUT
...
```

并且轴很多，PC→控制器通讯负担会明显上升。

### 16.2 周期上报

相关 API：

```text
ZAux_SetAutoUpCallBack
ZAux_CycleUpEnable
ZAux_CycleUpDisable
ZAux_CycleUpGetRecvTimes
ZAux_CycleUpForceOnce
ZAux_CycleUpReadBuff
ZAux_CycleUpReadBuffInt
```

手册说明周期上报：

- 需要 `zmotion.dll` 与控制器固件同时支持；
- 仅网口连接可使用周期上报；
- 可减少 PC 主动轮询时间。

可上报内容包括：

```text
VP_SPEED
MPOS
DPOS
MSPEED
AXISSTATUS
FE
MOVES_BUFFERED
IDLE
MOVE_CURMARK
MARK
VECTOR_BUFFERED
MTYPE
DRIVER_FE
DRIVER_TORCH
DRIVER_STATUS
IN
OUT
AIN
AOUT
TABLE
```

### 16.3 推荐的软件刷新架构

> 本小节是工程化整理，不是手册规定的唯一架构。

```text
Communication Service
  │
  ├─ 低频：控制器信息、配置
  ├─ 中频：轴状态、位置、IO
  └─ 高频需求：周期上报 / 控制器侧逻辑
          │
          ↓
Application State
          │
          ↓
UI 只读取状态快照
```

这样可以避免 WinForms/WPF 每个控件自己去直接调用 DLL。

---

## 17. RTSys 调试

RTSys 是开发和排查问题的重要工具。

### 17.1 仿真器

打开 RTSys 仿真器后，可通过：

```text
127.0.0.1
```

使用 `ZAux_OpenEth` 连接仿真环境。

### 17.2 轴参数

RTSys 可以直接观察/修改：

```text
ATYPE
UNITS
ACCEL
DECEL
SPEED
CREEP
LSPEED
MERGE
SRAMP
DPOS
MPOS
IDLE
LOADED
MSPEED
MTYPE
REMAIN
AXISSTATUS
...
```

当 C# 程序“发了命令但设备行为不对”时，RTSys 的轴参数页面通常比单看 C# 日志更容易定位问题。

### 17.3 程序运行错误

手册建议：

```text
出现控制器程序错误时，不要马上重启
→ 用 RTSys 附加到当前程序
→ 查看程序内部状态和出错位置
```

还可在命令栏使用：

```text
?*task
```

查看任务相关错误信息。

---

## 18. 常见故障速查

### 18.1 控制器连接不上

检查顺序：

```text
PC 与控制器是否同网段
→ 控制器默认 IP 是否 192.168.0.11
→ Ping 是否正常
→ 网线/交换机
→ Windows 防火墙
→ 无线网卡是否与有线网卡产生路由冲突
```

### 18.2 运动指令成功但电机不动

优先检查：

```text
ATYPE
限位输入
报警输入
INVERT_IN
轴状态
总线轴是否使能
驱动器是否报警
```

### 18.3 Cancel 后还继续运动

检查：

```text
是否只取消了当前运动
缓冲中是否还有 MOVE
是否应使用 Cancel 模式 2
DECEL / FASTDEC 是否正确设置
```

### 18.4 连续插补不连续

检查：

```text
MERGE 是否开在 BASE 主轴
轨迹段是否过短
PC 下发速度是否跟得上
缓冲是否不足
速度/加速度是否不合理
```

### 18.5 圆整圆不执行

手册提示：整圆插补应使用相对圆弧方式，不应使用绝对圆弧方式。

### 18.6 数据掉电丢失

```text
TABLE → 本来就不掉电保存
VR    → 需确认具体型号是否真正支持掉电保存
Flash → 可保存，但不能高频写入
```

---

## 19. C# 工程推荐分层

> 本章是根据手册 API 特性整理出的工程化建议，不是厂家官方类库架构。

不建议在每个 Button_Click 中直接写几十行 `ZAux_...`。

推荐：

```text
UI
│
├─ MainView / HMI
│
Application
│
├─ MotionService
├─ HomingService
├─ IoService
├─ AlarmService
│
Infrastructure
│
├─ ZmotionController
├─ ZmotionAxis
├─ ZmotionBus
└─ ZmotionNativeAdapter
        │
        └─ zmcaux.cs / DLL
```

### 19.1 Controller 层

职责：

```text
Connect
Disconnect
IsConnected
ControllerInfo
Error translation
```

### 19.2 Axis 层

建议暴露业务友好的方法：

```csharp
public interface IMotionAxis
{
    Task MoveRelativeAsync(double distance, CancellationToken ct);
    Task MoveAbsoluteAsync(double position, CancellationToken ct);
    Task HomeAsync(CancellationToken ct);
    Task StopAsync();
}
```

底层再把这些动作映射到：

```text
ZAux_Direct_Single_Move
ZAux_Direct_Single_MoveAbs
ZAux_Direct_Single_Datum
ZAux_Direct_Single_Cancel
```

### 19.3 状态对象

建议把一次通讯结果整合成状态快照：

```csharp
public sealed record AxisState(
    double CommandPosition,
    double ActualPosition,
    double ActualSpeed,
    bool IsIdle,
    int AxisStatus,
    double FollowingError);
```

这样 UI 不需要知道 `DPOS/MPOS/IDLE` 的底层调用细节。

---

## 20. 一个推荐的应用状态机

工业设备不要仅靠“按钮是否可按”控制流程。

建议至少定义：

```text
Disconnected
    ↓
Connected
    ↓
Initialized
    ↓
Homing
    ↓
Ready
    ↓
Running
 ┌──┴────┐
Paused   Stopping
 │        │
 └──→ Ready
    ↓
Fault
```

例如：

```text
Disconnected
→ 禁止所有运动

Connected
→ 只允许初始化/诊断

Ready
→ 允许手动和自动

Running
→ 禁止改关键轴参数

Fault
→ 禁止再次运动，直到故障条件消除
```

该状态机属于应用层工程设计，厂家手册并未规定具体类结构。

---

## 21. 最小开发流程

如果从零开始做一个 C# 项目，可按下面顺序：

```text
① 建立 C# 工程
   ↓
② 加入 zmcaux.cs
   ↓
③ 部署 zauxdll.dll + zmotion.dll
   ↓
④ using cszmcaux
   ↓
⑤ OpenEth
   ↓
⑥ 检查返回值
   ↓
⑦ 设置 ATYPE / UNITS
   ↓
⑧ 设置 SPEED / ACCEL / DECEL / FASTDEC
   ↓
⑨ 配置限位 / 报警 / 原点
   ↓
⑩ 回零
   ↓
⑪ 读取 IDLE / AXISSTATUS
   ↓
⑫ 单轴或插补运动
   ↓
⑬ 用运动缓冲维持连续轨迹
   ↓
⑭ 运行中刷新 DPOS / MPOS / IO / 报警
   ↓
⑮ 停止时正确清理缓冲
   ↓
⑯ Close
```

---

## 22. 常用 API 速查表

| 场景 | 推荐 API |
|---|---|
| 以太网连接 | `ZAux_OpenEth` |
| 断开连接 | `ZAux_Close` |
| 轴类型 | `ZAux_Direct_SetAtype` |
| 脉冲当量 | `ZAux_Direct_SetUnits` |
| 速度 | `ZAux_Direct_SetSpeed` |
| 加速度 | `ZAux_Direct_SetAccel` |
| 减速度 | `ZAux_Direct_SetDecel` |
| 规划位置 | `ZAux_Direct_GetDpos` |
| 反馈位置 | `ZAux_Direct_GetMpos` |
| 相对定位 | `ZAux_Direct_Single_Move` |
| 绝对定位 | `ZAux_Direct_Single_MoveAbs` |
| 连续正/反转 | `ZAux_Direct_Single_Vmove` |
| 单轴停止 | `ZAux_Direct_Single_Cancel` |
| 所有轴快速停止 | `ZAux_Direct_Rapidstop` |
| 回零 | `ZAux_Direct_Single_Datum` |
| 回零状态 | `ZAux_Direct_GetHomeStatus2` |
| 相对直线插补 | `ZAux_Direct_Move` |
| 绝对直线插补 | `ZAux_Direct_MoveAbs` |
| 连续插补 | `ZAux_Direct_SetMerge` |
| 缓冲数 | `ZAux_Direct_GetMovesBuffered` |
| 缓冲是否还有运动 | `ZAux_Direct_GetLoaded` |
| 数字输入 | `ZAux_Direct_GetIn` |
| 数字输出 | `ZAux_Direct_SetOp` |
| 模拟量输入 | `ZAux_Direct_GetAD` |
| 模拟量输出 | `ZAux_Direct_SetDA` |
| VR | `ZAux_Direct_SetVrf/GetVrf` |
| TABLE | `ZAux_Direct_SetTable/GetTable` |
| EtherCAT 初始化 | `ZAux_BusCmd_InitBus` |
| SDO | `ZAux_BusCmd_SDORead/SDOWrite` |
| PDO | `ZAux_BusCmd_NodePdoRead/Write` |
| 未封装 RTBasic 命令 | `ZAux_DirectCommand` / `ZAux_Execute` |
| 周期上报 | `ZAux_CycleUpEnable` |
| 调试 | RTSys |

---

## 23. 建议的第一版软件功能清单

一个实际可用的 C# Zmotion 上位机，第一版建议先完成：

```text
连接管理
轴参数配置
单轴 JOG
绝对/相对定位
回零
位置/速度/状态显示
正负限位与报警显示
数字 IO 监控
急停/停止软件逻辑
多轴直线插补
运动缓冲监控
错误码日志
RTSys 联调
```

第二阶段再增加：

```text
SP 轨迹
圆弧/空间插补
自动上报
EtherCAT SDO/PDO
高速锁存
位置比较输出
电子凸轮/电子齿轮
PT/PVT 类轨迹
机械手模型
```

---

## 24. 手册高级功能索引

V2.1.4 还包含以下高级功能：

```text
运动叠加
电子凸轮 / 同步追踪
高速锁存
位置比较输出
PT 运动
机械手模型
螺距补偿
反向间隙补偿
坐标循环
运动中同步 IO
Flash / 文件读写
控制器自动上报
```

这些功能不建议在项目刚开始时全部封装。先建立稳定的：

```text
连接 → 参数 → 状态 → 单轴 → 回零 → 停止 → IO → 插补
```

再逐步扩展。

---

## 25. 开发时最值得记住的 12 条规则

1. 所有关键 API 都检查返回值。
2. DLL、`zmcaux.cs`、控制器固件版本要作为一个整体管理。
3. 业务层用 mm/° 等工程单位，不要满项目散落脉冲计算。
4. `DPOS` 是规划位置，`MPOS` 是反馈位置。
5. `GetLoaded` 不是“轴停止”判断，停止看 `IDLE`。
6. 连续插补的 `MERGE` 要开在轴列表的第一个 BASE 轴。
7. 小线段轨迹必须考虑 PC 下发速度和控制器缓冲。
8. 停止功能必须正确设置 `DECEL/FASTDEC`。
9. Cancel 当前运动与清空缓冲是两个不同概念。
10. 高频状态不要无节制地逐个 API 轮询，可研究周期上报。
11. SDO 适合参数访问，不适合高频实时刷新。
12. 复杂实时动作优先考虑运动缓冲或控制器侧 RTBasic，而不是依赖 Windows 定时精度。

---

## 26. 与原手册章节对应关系

本文主要压缩整理了原手册下列内容：

```text
第 2 章  函数库的使用与封装
第 4 章  板卡连接初始化
第 5 章  运动控制参数设置
第 6 章  基本运动控制
第 8 章  硬件接口访问与配置
第 9 章  安全机制
第 10 章 板卡数据交互
第 11 章 总线相关
第 12 章 在线命令 / 自动上报 / 调试 / RTSys
第 14 章 返回值 / 快速入门 / 常见问题
高级功能篇
```

原手册仍应保留作为“API 参数和错误码字典”，本开发指南用于日常开发时快速确定：

```text
应该用哪类 API
调用顺序是什么
状态应该怎么判断
哪些地方最容易踩坑
```

---

## 27. 源码落地注意

由于厂家 C# 包装层 `zmcaux.cs` 已经负责把原生 DLL 映射到 C#，本指南没有擅自重写 P/Invoke 声明，也没有假定所有版本的 `ref/out` 参数完全一致。

实际编码时建议把你项目里使用的：

```text
zmcaux.cs
zauxdll.dll
zmotion.dll
控制器固件版本
```

统一纳入版本管理/发布清单。

这样后续升级 DLL 时，可以明确知道 C# 封装、DLL 和固件是否同步升级。

---

**文档依据：**《Zmotion PC 函数库编程手册 V2.1.4》  
**用途：** C# 项目设计、编码、联调和日常 API 速查  
