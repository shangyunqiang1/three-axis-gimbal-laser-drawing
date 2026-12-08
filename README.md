# 三轴云台激光绘图系统（Three-Axis Gimbal Laser Drawing）

基于 **.NET 8 WPF（Windows x64）**、**正运动（ZMotion）ECI3428 运动控制器**与**汇川 SV660N 伺服驱动**构建的三轴联动紫外激光轨迹绘图上位机与控制系统。系统通过 **X 轴直线导轨 + A 轴方位转轴 + B 轴俯仰转轴** 的三轴协同插补与光路逆解，将 DXF / DWG 矢量图案及内置图案实时投影并绘制在感光介质上。

![方案构想](doc/方案构想.png)

![三轴云台激光系统标定初始值](doc/系统标定/三轴云台激光系统标定初始值-v4.png)

## 核心功能

- **多角色运行界面（WPF）**
  - **演示操作员**：图案选择、自定义 CAD 图纸导入、纸面布局设置（纸距 $D_p$、幅面 $W \times H$、中心 $X_c$、上下偏置 $\Delta Z$、绘图时 X 往返开关）、轨迹预检、单张演示与批量循环演示。
  - **设备工程师**：控制器连接、伺服总线回零（模式 35 / 逐轴回零偏移写入与读回）、点动/轴状态监控、机构标定参数维护、TTL 激光控制、工艺配方参数配置。
  - **维护管理员**：本地角色账户密码管理、运行历史查询与系统诊断维护。
- **CAD 导入与内置图案**
  - 基于 `ACadSharp` 与自研 ASCII DXF 解析链路，支持 `.dxf` / `.dwg` 导入（`LINE`、`LWPOLYLINE`、`CIRCLE`、`ARC`、`ELLIPSE`、`SPLINE`、`POLYLINE` 等二维实体），并与内置图案共享同一套几何离散逻辑。
  - 内置图案支持五角星、爱心、雪花及 `Logo`。
- **三轴轨迹规划与控制**
  - 三轴几何建模与激光光路逆解、纸面投影细分（同时校验纸面段长上限与投影弦高容差）。
  - 支持从左往右分区绘制顺序排序、尖角保真、曲线按曲率连续限速、直线/曲线切换零速、空走沿后续轨迹延长线引入、X 轴余弦往返（固定 X / 手动往返 / 自动往返次数）。
  - 面向 `ECI3428`（512 槽位运动缓冲）的 `MovePause(mode=3)` 预填启动与动态流式补给控制，支持同步 TTL 激光开关与关光读回核验。
- **配套离线与现场工具**
  - `LaserDrawing.HardwareProbe`：连接控制器进行**只读**硬件状态探测（机型、固件、缓冲容量、回零、TTL 与轴/输入映射）。
  - `LaserDrawing.TrajectoryCli`：无需硬件即可执行离线轨迹规划验证，输出块数、预计时长与规划哈希。
  - [伺服电子齿轮比计算器](artifacts/servo-electronic-gear-calculator.html)：离线网页工具，辅助计算总线伺服电子齿轮比、位置单位与 32 位位置范围。

## 仓库结构

| 目录 / 文件 | 说明 |
| --- | --- |
| `src/LaserDrawing.App` | WPF 上位机主程序、角色视图与随包整机配置模板（`machine.sample.json`） |
| `src/LaserDrawing.Application` | 作业协调（`JobCoordinator`）、预检与运动规划编排 |
| `src/LaserDrawing.Domain` | 三轴运动学逆解、轨迹细分、分区排序、曲率限速与速度前瞻 |
| `src/LaserDrawing.Import` | DXF / DWG 解析与内置 CAD 图案资源加载 |
| `src/LaserDrawing.Device.Abstractions` | 运动控制器与轴控制抽象契约 |
| `src/LaserDrawing.Device.ZMotion` | 正运动 `zauxdll` / `zmotion` x64 原生适配层 |
| `src/LaserDrawing.Device.Simulator` | 离线/仿真设备适配器 |
| `src/LaserDrawing.Persistence` | 配方、图案库、播放清单、访问控制及 SQLite 运行历史持久化 |
| `src/LaserDrawing.Diagnostics` | 诊断导出与日志能力 |
| `tools/` | `LaserDrawing.HardwareProbe` 与 `LaserDrawing.TrajectoryCli` 诊断工具 |
| `tests/` | `LaserDrawing.Domain.Tests` 与 `LaserDrawing.Application.Tests` 自动化测试集 |
| `scripts/` | 打包发布脚本（`publish.ps1`、`build_installer.ps1`）及设计文档构建脚本 |
| `doc/` | 电气图纸与 BOM、系统标定图、操作说明、测试样例、控制器原生库与软件设计文档 |
| `laser-drawing-demo/` | 前端交互原型 Demo |
| [部署说明.md](部署说明.md) | 现场部署、首启配置、自检清单与重打包完整指南 |

## 环境要求

- **目标运行环境**：Windows 10 / 11 x64（自包含发布包无需额外安装 .NET；框架依赖版本需预装 .NET 8 Desktop Runtime x64）。
- **开发环境**：
  - .NET 8 SDK（解决方案固定目标平台为 `x64`）
  - WiX Toolset v5（可选，仅在执行 `scripts/publish.ps1` 生成 `.msi` 安装包时需要：`dotnet tool install --global wix --version 5.*`）

## 快速开始

### 构建与运行测试

```powershell
# 构建 Release 版本
dotnet build LaserDrawing.sln -c Release

# 运行全部单元测试与样例规划回归测试
dotnet test LaserDrawing.sln -c Release -p:UseAppHost=false
```

### 离线轨迹规划验证

```powershell
dotnet run --project tools\LaserDrawing.TrajectoryCli\LaserDrawing.TrajectoryCli.csproj -c Release -p:Platform=x64
```

### 构建交付发布包

```powershell
# 在 dist\ 下生成免安装目录、LaserDrawing-<版本>-win-x64.zip（及 .msi 安装包）
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1
```

详细安装步骤、配置文件位置及上线前自检流程请参阅 [部署说明.md](部署说明.md) 与 [软件操作说明（v0.2.3）](doc/三轴云台激光绘图软件操作说明_v0.2.3.doc)。

## 硬件与技术资料

- **电气图纸**：[三轴云台激光绘图电气图纸.pdf](doc/电气图纸/三轴云台激光绘图电气图纸.pdf)
- **电气元件清单**：[电气BOM.xlsx](doc/电气图纸/电气BOM.xlsx)
- **机械与光路标定参考**：[系统标定图纸](doc/系统标定)（含 [标定初始值-v4](doc/系统标定/三轴云台激光系统标定初始值-v4.png) 与 [标定参数标注图-v2](doc/系统标定/三轴云台激光系统标定参数标注图-v2.png)）
- **CAD 导入测试样例**：[测试样例说明](doc/测试样例/README.md)
- **控制器原生库与手册**：[库文件](doc/库文件) 与 [Zmotion PC函数库编程手册 V2.1.4.pdf](doc/Zmotion%20PC函数库编程手册%20V2.1.4.pdf)
- **软件设计文档**：[设计文档目录](doc/软件设计)

## 安全与部署须知

1. **软件停止不可替代物理急停**：界面中的「停止演示」「停止批量演示」及轴「停止」依赖 PC 与控制器通信，现场调试及运行务必配备独立可靠的物理急停与激光安全联锁。
2. **激光安全防护**：紫外激光器调试及运行期间需按规范做好防护，避免光束直射人员或非目标反射面；软件在 TTL 关闭读回未确认时会自动进入故障锁定。
3. **首次部署修改初始密码**：首次运行会在 `%LocalAppData%\LaserDrawing\access-control.json` 创建默认本地账户，请参照 [部署说明.md](部署说明.md) 及时修改初始密码。
4. **实机参数核对**：随包 `machine.sample.json` 含参考配置模板，更换设备、调整机械结构或控制器后，请务必重新标定并核对软限位与轴映射。
