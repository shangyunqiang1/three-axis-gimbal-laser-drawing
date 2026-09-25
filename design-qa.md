# Design QA — 设备工程师工作区

## Source of truth

- Visual language: `laser-drawing-demo/design-reference-option-2.png`
- Interaction reference: `laser-drawing-demo/src/App.jsx`. The Demo defines eight engineer tabs; the WPF implementation ships six. Two Demo tabs have no counterpart page: 轴设置 and 软限位. Axis drive parameters, input mapping, homing parameters and soft limits are owned by the vendor RTSys tool and written into `machine.json`; the app only reads, displays and validates them.
- Implementation: `src/LaserDrawing.App/EngineerWorkspace.xaml`, a single `UserControl` hosting a `TabControl`; state lives in `EngineerViewModel` and `MachineConfigurationEditorViewModel`.

## Test matrix

- Viewports: 1440×920 and 1160×720 at 96 DPI.
- State: 设备工程师身份；真实控制器离线；每个标签分别被选中。
- Automated evidence: `MainWindowRenderingTests.Engineer_tabs_render_only_the_selected_task` covers all six engineer tabs at both viewports (12 theory cases), verifies the selected-task marker, confirms that exactly two manual-laser buttons (打开激光/关闭激光) exist and only on 激光控制, checks the fixed 软件停止 button is inside the viewport, and rejects binding path/update errors in the role render suite.
- Render artifacts: `.tmp/engineer-ui-qa-20260914/设备工程师-*-1440x920.png` and `.tmp/engineer-ui-qa-20260914/设备工程师-*-1160x720.png`.
- Side-by-side comparison: `.tmp/engineer-ui-qa-20260914/reference-vs-laser-control-1160x720.png`.

## QA history

1. First render failed because `EngineerWorkspace` referenced a button style owned by `MainWindow`; moved the primary button style into the extracted control.
2. First visual pass placed the safety checklist above the hold controls, pushing the core interaction too far below the fold. The live status, unlock, hold, and explicit-off controls were moved ahead of the checklist.
3. Safety review found that a confirmed TTL-ON snapshot could be mistaken for an unsafe pre-start state during refresh. Active-session and armed-session validation are now separate.
4. Safety review found no persistent visual treatment for an unconfirmed OFF readback. Added a red persistent fault-lock alert and coordinator-level motion rejection.
5. The manual-laser interaction was later simplified from an arm/hold flow to a click toggle: 打开激光 and 关闭激光, with the same persistent fault lock when the OFF readback is not confirmed. Entries 2 and 3 above describe the earlier hold/arm design and no longer match the current controls. `RunRecordDisplay` still carries an unreferenced `ManualLaserArmed` label from that flow.
6. The 轴设置 tab was removed, taking the engineer workspace from seven tabs to six. Axis drive parameters, input mapping, homing parameters, jog parameters and soft limits are now owned by the vendor RTSys tool and written into `machine.json`; `MachineConfigurationEditorViewModel` edits only kinematics calibration, TTL configuration and recipes. The TTL channel and active level gained an online save: with a controller connected, both the previous and the new output are forced OFF and the new mapping is read back before the save reports success; with no controller connected the file is updated and the new mapping takes effect on connect. The save path writes only the laser fields — the controller IP and axis mapping are preserved — and asserts that no axis parameters are written to the controller. Every entry above that mentions the 轴设置 page or in-app axis parameter writing describes the earlier design.

## Final result

- **Passed:** six-page task separation, contextual guidance, offline blocker, native tab selection, 1440×920 and 1160×720 rendering, fixed software stop visibility, and normal laser-control layout.
- **Passed:** manual-laser controls are visible without scrolling at 1440×920; at 1160×720 the page remains vertically scrollable while the global software stop stays fixed and visible.
- **Passed (last executed run, 2026-09-14):** full solution build has zero warnings/errors; 189 tests passed (29 domain + 160 application/UI/device).
- **Executed 2026-09-19 (.NET SDK 10.0.401, net8.0 targeting packs present):** Debug and Release both pass 207 tests (30 domain + 177 application/UI/device) with zero warnings. The earlier note that this environment had no .NET SDK no longer applies.
- **Blocked from physical QA:** real TTL ON/OFF and failure-lock screenshots require a connected, P0-approved ECI3428 test rig. The simulator intentionally refuses physical manual laser activation and never fabricates an ON readback.

## 操作员页变更（2026-09-19 追加）

超出本文件原有的“设备工程师工作区”范围，一并记录两项操作员页变更。

### 图案库

- 图案来源区新增「保存到图案库」、已保存图案列表与「删除所选图案」；五套内置图案的推荐配方统一为「演示」。
- Render artifacts: `.tmp/pattern-library-qa/操作员-自定义图案库-1440x920.png` and `-1160x720.png`, produced by `MainWindowRenderingTests.Saved_custom_patterns_render_as_selectable_cards_in_the_custom_source` when `LASER_DRAWING_UI_QA_DIR` is set.
- Automated evidence: that test asserts a saved pattern renders as a card in the custom source, the thumbnail binds `PreviewGeometry` and is the same object as the card geometry, selecting it drives the shared preview and `DrawingName`, 保存到图案库 is disabled because the content is already stored, and 删除所选图案 is enabled. Both viewports render the card in full.
- Layout correction: the first pass nested a `ScrollViewer` inside the custom panel; at 1160×720 the available height was too small and the saved card was clipped in half. Removing the nested scroll and letting the page's own scroller handle overflow fixed both viewports.
- Recipe decision: all five built-in patterns now recommend 演示, so selecting any built-in card lands on the demo recipe. This differs from the Demo prototype, which recommended 精细 for the lotus and snowflake; recorded as A-13 in the product design document.

### 移除现场安全确认勾选框

- 纸面设置栏不再有「我已完成现场安全确认」勾选框，预检与启动都不再校验该项；人工确认参数已从应用层预检接口整体删除。
- Render artifact: `.tmp/safety-confirmation-qa/内置图案-莲花.png`（1440×920，由 `Builtin_pattern_preview_tracks_the_selected_pattern_content` 生成）。纸面设置栏现在是 `纸面距离 / ΔD / 有效距离 Dcorr / W / H / Xc / ΔZ` 接「进入预检」「开始本次演示」「暂停当前作业」「工程设置」，无空行或错位。
- Automated evidence: 全量测试通过；`Offline_roles_render_and_keep_software_stop_visible` 遍历整个可视树拒绝任何绑定错误，因此移除勾选框后没有残留绑定。
- Coverage note: the test that previously asserted “un-checking the confirmation mid-read discards the stale precheck result” was retargeted to edit a paper parameter instead, keeping the invariant that any pending device read discards an outdated precheck result.
- Safety note: 该确认原本是“最终交付无硬件急停”的一条缓解措施。界面仍常驻「软件停止（非急停）」提示，现场无人进入危险区域改由操作纪律与现场值守保证；记录为 A-14，说明书与验收不得表述为“软件已确认现场安全”。

### 控制器自动连接

- 启动后软件自行尝试连接控制器，未连上则每 3 秒重试，运行中掉线也自动恢复；「连接」按钮保留为兜底。未连接且正在自动重试时状态带显示「未连接真实设备（正在自动连接）」。
- Automated evidence: `AutoConnectRunnerTests` 覆盖立即尝试（不等第一个间隔）、失败重试直到成功且成功后再不发起尝试、从掉线状态自动恢复、已连接时不打扰、停止运行器不移除已建立的会话，以及 11 个状态的尝试矩阵（`Offline`/`Unknown` 允许，`FaultLocked` 明确不允许）。`DeviceMonitorTests.Stops_polling_once_the_connection_is_lost` 断言会话丢失后不再反复读快照。`MainWindowViewModelTests.Ttl_save_never_claims_a_controller_side_effect_without_a_session` 断言未连接或会话丢失时，TTL 保存都不会声称已对控制器生效。
- Behaviour change worth noting for QA: 连接失败会把状态从「未连接」变为「状态未知」，因此失败后的界面状态带显示的是「状态未知」而不是「未连接」；这是协调器既有的状态语义，不是新增缺陷。
- Not covered by automated QA: 真实控制器的连接耗时。`ZAux_OpenEth` 是同步阻塞且不响应取消的原生调用，自动尝试全程在后台线程，界面不会被冻结；实测需要一台可应答的 ECI3428。

### 批量演示（多图播放清单 + 无限循环 + 图间间隔）

- 批量演示区最初放在预览下方：播放清单缩略图序列（点选）、加入当前图形、删除所选、上移、下移、清空、循环演示开关、图间间隔秒数与开始/停止批量按钮，外加固件状态与进度文字。
- Layout correction（首版）: 首版把批量面板直接铺在预览下方，1440×920 可接受，但 **1160×720 下预览画布被挤成一条缝** —— 面板约占 180px，而中栏可用高度只有约 418px。当时改为默认折叠的 `Expander`（标题行常驻，可点开）。这一版已被下面的区域对调取代：面板移出中栏后不再需要折叠。
- **区域对调（2026-09-19，本轮）:** 按现场要求把「单张图演示」与「批量演示」两块区域互换：「进入预检 / 开始本次演示 / 暂停当前作业」连同预检结果移到中栏预览下方，预览说明与时长合并为一行。
- **定稿为顶部横幅（同日第二轮标注）:** 现场在截图里圈出三步指示条与批量区，要求「去掉三步条，换成播放清单」。已是：三步指示条（`1 选择图案 — 2 纸面设置 — 3 预检并开始`）从界面撤掉，其位置由横跨整页的批量演示横幅取代；横幅内为 Grid 三栏——左段标题与状态（清单张数、进度），中段播放清单缩略图（横向排列、超宽横向滚动、单行不拉高），右段 5 个清单编辑按钮 + 循环演示开关 + 图间间隔秒数 + 开始/停止批量演示（开始为主按钮）。纸面设置因此回到右栏顶部且恢复完整可见。三步条只是导航提示，撤掉不改变流程语义，产品/技术文档已按此改写。
  - Render artifacts: `.tmp/batch-demo-qa/操作员-批量演示-{1440x920,1160x720}.png`（清单 2 张图）与 `.tmp/batch-demo-qa/演示操作员-{1440x920,1160x720}.png`（清单为空），由渲染测试在设置 `LASER_DRAWING_UI_QA_DIR` 时生成。
  - 视觉复核结论：两个视口下横幅、清单与「开始批量演示」都在首屏；横幅实测约 95px 高（测试锁定 ≤150px）。代价在中栏预览：1440×920 下约 390px（可用），1160×720 下约 195px——横幅占走了原三步条的约 68px 再额外要了约 27px，单张演示区已压到极限，故把渲染测试的预览下限从 200px 调整为 190px 并注明这是最小视口的底线。
  - 同时修复：`PrimaryButton` 此前没有禁用触发器，清单为空时「开始批量演示」虽然禁用却仍是蓝色可点外观（与 A-17 角色按钮同一类缺陷）；现补 `IsEnabled=False` 触发器（背景 `#A9B4C2`），批量运行中被禁用的「进入预检/开始本次演示」也随之可见地灰化。
- **第三轮标注（2026-09-19）：运行动作下沉 + 批量预检 + 单张演示折叠。** 现场在截图上圈了三处：①把「开始/停止批量演示」从横幅移到右栏纸面设置下方并且**放大**；②「增加批量演示的预检」；③「进入预检 / 开始本次演示 / 暂停当前作业」这一排「缩小，并增加折叠」。已实现：
  - 横幅只留清单与清单设置（左段标题与状态、中段缩略图、右段 5 个编辑按钮 + 循环演示 + 图间间隔）；右栏纸面设置下方新增「批量演示」区，三个整栏宽按钮 批量预检 / 开始批量演示（主按钮）/ 停止批量演示，高度 46px（实测 ≥100×44）。
  - **批量预检**（新增 `PrecheckBatchCommand`）：对清单每张图各做一次规划 + 只读预检，不产生运动，逐张列出失败原因（`模型未标定` / `打印区域 W/H 必须大于 0` 之类都会作为结论文字）；`CanStartBatch` 增加「最近一次批量预检通过」条件，未预检或被作废时开始按钮灰化，悬停显示 `StartBatchBlocker`（工具提示在禁用态仍显示）。纸面参数、配方、清单编辑、设备状态变化都会作废结论；同参数下连续跑多轮不必重复预检（批量开始时只作废单图计划）。批量预检**不替代**逐图预检：运行中每张图仍在绘制前独立规划与预检。
  - 中栏改为默认折叠的「单张图演示」`Expander`（按钮 32px 高），预检结果与失败清单留在折叠区下方常驻可见，避免预检结论被折叠藏起来。
  - Render artifacts: 同上两组截图（`操作员-批量演示-*` 清单 2 张图、`演示操作员-*` 清单为空）。
  - 视觉复核结论：1440×920 下右栏批量预检/开始/停止三个按钮均在首屏（停止按钮底边 y≈825 < 920）；1160×720 下右栏需要滚动才能看到这三个按钮——纸面设置（7 行 × 44px）加上批量区已超出约 346px 的栏高，渲染测试据此刻意只在 ≥1440 宽度断言「首屏内」。中栏预览因单张演示折叠回到约 245px（1160×720）/约 440px（1440×920），测试下限从 190px 上调到 220px。
- Automated evidence: `Batch_playlist_renders_as_a_full_width_banner_above_the_columns` 在两个视口下断言清单渲染出与 `BatchPlaylistCards` 等量的缩略图、数据上下文是 `BatchPlaylistCard`、五个横幅编辑按钮存在、循环开关选中、三步条的「选择图案」文字已不存在、横幅在三栏之上且横跨整页（宽度 ≥ 视口 − 80px）、横幅高度 ≤150px；三个运行动作在横幅之下、右栏内、≥100×44，未预检时开始按钮禁用且提示含「请先批量预检」，停止按钮禁用；单张演示区在预览下方且默认折叠，展开后三个按钮高度 ≤34px；预览高度 ≥220px。视图模型侧新增 `Batch_start_waits_for_a_passing_batch_precheck`（未预检不可开始 → 预检通过可开始 → 改纸面参数作废 → 改图间间隔作废）与 `Batch_precheck_reports_the_blocker_and_keeps_the_start_disabled`（无效纸面下预检给出「批量预检未通过：打印区域 W/H 必须大于 0。」且开始保持禁用）。`Offline_roles_render_and_keep_software_stop_visible` 断言空清单下「开始批量演示」禁用且背景为 `#A9B4C2`。全量 **275 项**（Domain 30 + Application 245）在 Debug 与 Release 下通过——本文件前面出现的 238/244/273 项是当时的历史数字。
- Behaviour worth noting for QA: 批量运行期间纸面输入与「进入预检/开始本次演示/暂停当前作业」被禁用，纸面与配方在点击开始时快照；批量期间（含图间间隔）工程师页的手动出光按钮变灰，回零/点动/在线改参数会被协调器以「批量演示进行中」拒绝。

### 页头收紧：状态带撤销、身份文字删除（2026-09-19 现场标注）

- 现场在截图上圈了三处：状态带整条「去掉」（其中「控制器 ECI3428」标为去掉）、页头「身份：演示操作员（免密）」标为「这个也不显示」、状态带用箭头指向页头右侧标为「缩小放到这里」。
- 已实现：六格状态带（`Grid.Row=1`，高 62px）整条删除，根网格去掉该行；页头右侧改为两行——第一行「● 连接状态　作业状态 <状态>」（状态保持蓝色加粗），第二行是**单行精简状态**「X: 1529.00 mm　A: 69.00°　B: 0.00°　未回零　激光关闭　缓冲未核验」（10px 灰字、右对齐）。现场随后反馈首版折行太长（「精简一下，一行显示」），故 `DeviceStatusCompact` 用短标签并把长文案移到悬停提示 `DeviceStatusSummary`（含「输出已确认关闭」「未核验 · 容量 512」与执行进度）：精简只改措辞，不改语义，安全措辞仍可查。控制器型号不再出现在操作员页（连接状态已表达连接与否；型号在维护页可见）。`MainWindowViewModel.CurrentIdentityText` 与页头绑定一并删除。
- 收益：页高还给三栏约 62px——1160×720 下中栏预览回到约 250px，右栏纸面设置七行与批量区同屏可见。
- Render artifacts: `.tmp/batch-demo-qa/演示操作员-{1440x920,1160x720}.png`（离线态，页头显示「坐标 状态未知 · 零点 状态未知 …」）。
- Automated evidence: `Offline_roles_render_and_keep_software_stop_visible` 追加断言：可见文本中不再出现以「●」开头的状态格标签、不再出现「当前身份」、「作业状态」只出现一次、离线状态行为「未连接真实设备，状态未知」。`Device_status_compact_line_is_one_short_line_and_keeps_the_long_wording_as_tooltip` 在接上模拟控制器后断言精简行为单行、含坐标/回零/激光/缓冲四段、不含长分隔符「 · 」与「容量」，且长文案仍含「输出已确认关闭」与「容量」。断言只统计可见子树——未显示的角色页仍在可视树里，直接遍历整棵树会命中工程师/维护页的「控制器」字样（首次写断言时正是踩了这个坑，`IsVisible` 在未显示窗口里恒为 false，改用自写的祖先可见性判定 `IsShown`）。全量 **276 项**（Domain 30 + Application 246）在 Debug 与 Release 下通过。

### 选中态可辨识（2026-09-19 现场反馈）

- 现场反馈：「选中时，要跟鼠标放在上边那种效果，不然不知道选中的哪个」——内置图案卡与播放清单槽位此前只有悬停底色，选中项没有任何标记。
- 已实现：内置图案卡、已保存自定义图案卡、播放清单槽位、以及「内置图案/自定义图案」来源开关统一使用应用既有的选中配色（底色 `#EAF3FF` + 2px `#0B63D9` 描边，与选中角色按钮、选中维护页签同一套）。选中态优先于悬停底色，指针停在任何卡上都不会盖掉当前选中项。
- 实现方式：新增 `SelectionMarkConverter`（`IMultiValueConverter`，引用比较卡片与 `Operator.SelectedPattern`/`SelectedCustomPattern`/`SelectedBatchItem`）驱动卡片样式，来源开关用 `IsBuiltInPatternSource`/`IsCustomPatternSource` 布尔触发同一个 `SelectableCardButton` 基样式。**没有**把选中标志放进卡片记录：记录不能继承普通类（CS8864），而写在记录里会让选中状态参与记录相等性，改动卡片比较语义。
- Render artifact: `.tmp/batch-demo-qa/操作员-选中态-1440x920.png`（选中「爱心」，清单槽位 1 选中，来源开关「内置图案」高亮）。
- Automated evidence: `Selected_cards_and_the_active_pattern_source_are_visually_marked` 断言内置图案卡中恰好一张带选中底色且就是 `SelectedPattern`、播放清单中恰好一个槽位带选中底色且就是 `SelectedBatchItem`、来源开关只有当前来源带选中色，切换图案与清单选中项后标记随之转移。全量 **276 项**（Domain 30 + Application 246）在 Debug 与 Release 下通过。

## 运动口径：待机位动作序列与控制器软限位（2026-09-19 现场标注）

现场提出四条：演示开始前先关激光、回待机位 X0/A0/B0 再开始；结束后同样关激光、回待机位；结构逆解要考虑软限位，软限位从控制器读取；手动动作页定位同样按控制器软限位。

- **演示动作序列（A/B）**：`TrajectoryPlanner.PlanContours` 在计划首尾各加一条 TTL 关闭的空移腿到 `AxisPoint.Standby`（X0/A0/B0）。空移腿随计划下发，所以「先关光 → 回待机 → 再开始」和「绘制完 → 关光 → 回待机」是控制器按顺序执行的两段，而预检会按生效软限位一并校验待机点是否可达、轴是否已回零。收尾空移并入最后一块并承担块边界——首版把它单独追加，缓冲编译器因「块必须以 TTL 关闭开始和结束、且不允许只剩一个命令的尾块」直接拒绝，这是本轮唯一一次结构返工。**操作员停止/暂停不回待机**：`StopAsync`/`PauseAsync` 仍只关光与清缓冲，停止后设备停在原地，不产生计划外运动。
- **软限位来源（C/D）**：`ZMotionController.RefreshSoftLimitsAsync` 通过 `ZAux_DirectCommand` 查询 `?FS_LIMIT(n)`／`?RS_LIMIT(n)` 读取控制器限位（连接时读取，预检与每次点动/定位前重读），`machine.json` 降为离线兜底且绝不放宽；`AxisMotionLimits.SoftLimitsFromController` 标记来源。`JobCoordinator.AxisSoftLimits` 是唯一出口：结构逆解经 `Func<SoftLimits>` 每次求解现取（失败信息报控制器给出的实际数值，不再写死 ±75/±38/±25），预检新增「轨迹或空移超出软限位」校验，按住定位沿用它拒绝越界目标。
- **未做的取舍**：停止/暂停不回待机（见上）；限位读取失败时沿用配置值并在预检里以配置数值判断，而不是拒绝一切运动——现场若希望「读不到控制器限位就禁止演示」，需要把这条改成硬门禁。
- Automated evidence：`A_demo_plan_reaches_the_controller_with_laser_off_and_the_standby_legs`（首末命令的目标与 TTL 状态）、`Soft_limits_come_from_the_controller_and_reject_a_plan_a_wide_config_would_allow`（控制器收紧 X 到 ±1 mm 后按现值拒绝）、`Positioning_uses_the_controller_limits_not_the_local_configuration`（±5 mm 拒绝、放宽后放行，且动作前重读过控制器）、`Structural_inverse_uses_the_controller_limits`（逆解失败信息报 ±1°，不再出现本地 ±38°）、`Soft_limits_are_read_from_the_controller_and_outrank_the_configuration` 与 `A_controller_that_does_not_answer_keeps_the_configured_limits_in_force`（控制器读数的优先级与失败兜底）、`Planner_turns_ttl_off_between_separate_imported_contours` 更新为首尾含待机腿的 TTL 序列。全量 **283 项**（Domain 30 + Application 253）在 Debug 与 Release 下通过。
- Not covered：真实控制器上 `?FS_LIMIT` 查询的实际返回格式与单位（按 Zmotion 参数查询语义实现，需在 P0 实机闸门用一台可应答的 ECI3428 核对：查询返回工程单位、与 RTSys 写入值一致）。

## 计算机操作现场评审与修复（2026-09-19）

用 Computer Use 启动 Release 版本（连到本机 `zsimu` 控制器模拟器，自动连接成功）实际操作后发现并修复三处问题。

- **未核验的缓冲语义被当成「缓冲非空」**（最严重）：适配器在 `BufferStateVerified=false` 时返回的哨兵值把「无法核验」表达成「缓冲非空」，于是预检恒报 `运动缓冲不为空。`（设备实际空闲），且工程页导航条件含缓冲为空 → **发布版在出厂配置下永远进不了工程/维护页**，提示还是无法执行的指令。修法：`BufferSnapshot` 增加 `Verified`；未核验时预检报「运动缓冲状态未核验：请在 machine.json 中确认缓冲语义」，状态带显示「未核验 · 容量 512」；导航门禁改为只要求已连接 + 三轴静止，`IsEmpty` 的保守语义与全部运动门禁保持不变。现场复核：角色按钮由 `disabled` 变为可用，点击后进入口令登录，登录后工程页 6 个页签与三轴卡片正常，预检失败项由假失败变为准确表述。
- **禁用角色按钮没有禁用视觉态、也看不到原因**：`RoleButton` 的 `Foreground` 覆盖了主题的禁用画笔，且 `ToolTip` 在 `IsEnabled=false` 时默认不弹出。修法：`IsEnabled=False` 触发器（背景 `#F2F4F7`、前景 `#A9B4C2`）+ `ToolTipService.ShowOnDisabled`。`Offline_roles_render_and_keep_software_stop_visible` 新增断言锁定这两点。
- **状态带「指令 1」误导**：同一哨兵值被显示成"控制器里排着 1 条指令"。修法：未核验时显示「未核验 · 容量 N」。

- Render evidence: `.tmp/pattern-library-qa/`、`.tmp/batch-demo-qa/`；现场评审用 Computer Use 截图为临时观察，未落盘。
- 复核命令：`dotnet test LaserDrawing.sln -c Release -p:UseAppHost=false`（240 项通过，含新增的适配层未核验用例、预检未核验用例、导航解除死锁用例与禁用样式断言）。
- 现场发现的环境事实：本机 `zsimu.exe`（正运动控制器模拟器）监听 502 端口，`RTSys.exe` 打开的是 `tests\ZProject_test1.zpj` —— 这解释了 `tests/` 下那四个未跟踪的 `.ini/.bas/.zpj` 文件是控制器工程导出物，不是测试夹具。

## 手动动作页二次调整：可设步进、每轴回零灯与坐标（2026-09-19）

产品要求：点动最大步进放在 JOG 上方并且可以设置，默认 1.0、不得小于 0；定位目标默认 0.0；两者显示两位小数。现场标注另加两条：每轴要显示坐标与回零指示灯，页面底部的明细行不要显示。

- **上限改为操作员输入**：每轴一个两位小数的输入框，位于 JOG 上方；`machine.json` 的 `engineering.<轴>.jog.maxDistance` 降级为初始值（未配置或为 0 时用默认 1.00），界面值在本次运行内生效且**不写回配置**——这样既满足“可以设置”，又不破坏“轴参数由 RTSys 维护”的边界。协调器改为接收 `maxStep` 参数（`BeginJogHoldAsync`/`BeginPositioningHoldAsync`），并在按下前校验：负数或非有限数拒绝，**0 拒绝**（0 表示按住不会移动，界面上该轴的按住按钮也保持禁用并给出原因）。
- **两位小数**：新增 `DecimalField` 附加属性，输入框失焦或回车时按指定小数位格式化（“2” → “2.00”）；解析失败时保持原文，由动作自己报错。定位目标默认 `0.00`。
- **上限判定加提前量**：新增 `AxisMotionLimits.Decel`，`PredictStoppingDistance` 用实测计划速度与配置减速度估算停止距离（`v²/(2a)` + 一个读回周期），当“已移动 + 停止距离 ≥ 上限”即请求停止。没有这个提前量，默认 1.00 这种小步进会被 100 ms 读回周期与减速距离吞掉（实机 100 mm/s 时一个周期就是 10 mm）。速度或减速度不可用时退化为“到上限即停”。
- **每轴状态**：轴标题右侧常驻回零状态文字与指示灯（已回零绿 / 未回零灰 / 报警红 / 回零未确认），下方显示该轴伺服坐标（两位小数），都取自实际读回。
- **取消底部明细行**（现场要求）：设备的四条状态行不再显示；按住过程中的“已移动 / 剩余 / 目标”改为卡片标题下方的一条实时状态行，只在按住期间出现，松开即隐藏。
- Layout: 每轴压成四行（标题+灯 / 坐标 / 步进输入 / JOG+停止 / 定位目标+按住定位），两档视口都能完整看到三轴控件；1440×920 与 1160×720 的渲染见下。
- Render artifacts: `.tmp/hold-motion-qa/设备工程师-手动动作-{1440x920,1160x720}.png`。
- Automated evidence: 新增/更新 26 项断言——上限的零/负/非数拒绝与“配置缺失不再拒绝”、预测式停止（有速度时提前停、无速度时用满行程）、预测不可用时退化、输入默认值与两位小数、回零灯与坐标文本、0 步进禁用该轴按住按钮、以及渲染断言（6 个输入框都带两位小数、步进框在 JOG 上方、3 个回零指示灯、手动页不再有明细行）。全量 273 项在 Debug 与 Release 下通过，14 项文档测试通过。
- **现场验证**（Release + zsimu）：把 X 轴步进输入改成 `2`，失焦后显示 `2.00`；真实鼠标按下 JOG+ 后记录 `X 轴已达点动最大步进距离 2.000 mm（本次实际移动 7.000 mm）：按住动作已自动停止；松开按钮后可重新按住继续。`，X 从 1521 走到 1529 mm 即停；把步进改成 `0` 后该轴 JOG 按钮变为禁用（另外两轴仍可用），恢复 `1` 后重新可用；未回零的轴“按住定位”保持禁用，回零灯显示“未回零”。
- Behaviour worth noting for QA: 上限是“一次按住”的行程，不是绝对位置；判定带提前量，因此可能提前停下（最多约一个读回周期的行程），对限值语义属安全侧。界面值不落盘，重启后回到配置值或默认 1.00。

## 按住式点动、最大步进与按住定位（2026-09-19）

产品要求：JOG 改为按住动作、松开停止；一次按住到“最大步进距离”就不再移动；新增定位（输入目标坐标，按住动作、松开停止），且只有已回零的轴允许定位。实现与验证如下。

- **按住语义落在表现层**：新增 `HoldAction` 附加属性，`PreviewMouseLeftButtonDown` 捕获鼠标并执行“按下”，`PreviewMouseLeftButtonUp`、指针移出按钮、`LostMouseCapture`、`Window.Deactivated`、按钮被禁用与元素卸载执行“松开”；松开命令幂等。快速点按由按下令牌使在途的“按下”命令自我作废，不会留下没人停止的轴。
- **行程上限与自动停止在应用层**：`JobCoordinator` 保存按住会话（轴、方向、按下时的锚点坐标、上限、目标），每个状态读回周期（100 ms）更新已移动距离；达到上限或到达目标时请求停止并结束会话，因此继续按住不会再动，松开后重新按下按新坐标重新起算。上限来自 `machine.json` 的 `engineering.<轴>.jog.maxDistance`，**未配置时拒绝动作**（宁可不动也不无界运动）。适配器与协调器两层都校验：适配器在写动作前复核“已配置的回零状态位必须已回零”，协调器校验回零、行程与软限位并给出可执行文案。
- **定位**：按轴输入目标坐标，按住朝目标运动、松开停止、到达目标自动结束；使用 `ZAux_Direct_Single_MoveAbs` 单轴绝对定位，速度取点动速度，不复用绘制路径（因此不经过缓冲语义闸门），但要求已回零且目标在行程上限与软限位内。
- **Layout correction（渲染复核发现）**：首版把三个轴的“目标坐标 + 按住定位”追加在每列 JOG/停止之下，1440×920 与 1160×720 两档里轴控件被挤到折线以下（只露出 JOG 行的上半）。改为：把**控件放在卡片顶部、明细行放到下面**，每轴压缩成两行（`JOG−` `JOG+` `停止` 一行；目标输入框与“按住定位”同一行），并把卡片说明与明细提示缩短到 1–2 行。复核后两档视口都能看到三个轴的完整控件（含上限行与定位行）。
- Render artifacts: `.tmp/hold-motion-qa/设备工程师-手动动作-1440x920.png` 与 `-1160x720.png`（由新的 `Manual_motion_page_renders_hold_buttons_targets_and_travel_limits` 生成，另有既有的 `Engineer_tabs_render_only_the_selected_task` 覆盖全树绑定）。
- Automated evidence: 新增 25 例——按住/松开与限值自动停止、未配置上限时拒绝且不下发动作、同一时刻只允许一个按住会话、轴在运动时拒绝、定位的回零/行程/软限位三道拒绝、到达目标自动结束、软件停止与失联结束会话、适配器的单轴定位与回零复核、`jog.maxDistance` 的必填校验与编辑不丢失、界面启用态与文案、渲染断言（6 个 JOG/3 个停止/3 个按住定位/3 个目标输入框、每个按住按钮都绑定了按下与松开命令）。全量 270 项在 Debug 与 Release 下通过。
- **现场点按验证**（Release + zsimu，运行记录取自 `laser-drawing.db`，`machine.json` 的 `x.jog.maxDistance=20`）：
  - 真实鼠标按下再松开 X 轴 JOG+：`点动启动（按住）｜已向真实控制器下发 X 轴 JOG+（按住动作）：松开按钮立即停止，一次按住最多移动 20.000 mm。` → `点动已停止｜X 轴点动已停止（已松开按钮）：本次移动 22.000 mm。`，X 坐标 1477 → 1500 mm，作业状态回到 `就绪`。
  - 按住不放（用拖动保持按下）触发上限：`点动到达限值｜X 轴已达点动最大步进距离 20.000 mm（本次实际移动 20.000 mm）：按住动作已自动停止；松开按钮后可重新按住继续。`，X 停在 1521 mm 且**按住期间不再前进**；松手后没有产生第二条停止记录（松开是幂等空操作）。
  - 定位前置：即使把 `homedStatusMask` 配成 1，模拟器也不回报该状态位，界面显示 `定位条件：X 未回零 · A 未回零 · B 未回零`，三个“按住定位”按钮全部禁用（`未回零，不允许定位` 的原因通过禁用态与 ToolTip 给出，按钮按不下去，因此在这台设备上不存在“未回零却定位”的路径）。定位动作本身在单元测试与适配器测试中覆盖。
- Behaviour worth noting for QA: 限值判定在 100 ms 读回周期上，实际停止位置可能超出上限“一个周期的行程 + 减速距离”（模拟器上速度远高于配置值，因此这次几乎正好停在 20 mm；实机 100 mm/s 时量级为十余毫米）。上限值应按此留余量，界面同时显示限值与本次已移动距离。未配置 `maxDistance` 的既有 `machine.json` 在升级后按住动作会被拒绝并提示具体字段路径——这是有意的失败关闭，不是缺陷。

## 第二轮现场评审与修复（2026-09-19，含真实点按验证）

同一台机器、同一套 Release 产物与 `zsimu` 模拟器，按产品决定「未回零可以点动、回零，不可以开始绘制」逐条修复后**真的把按钮按下去了**（产品方明确授权点按回零/点动；模拟器上不会产生真实机械动作）。

- **口径定稿：未回零可回零与点动、不可开始绘制**（产品设计 A-18 / SAFE-03 改写）。评审发现实现与文案相悖：文案写着“未回零不阻止回零与点动”，但 `EnsureEngineeringIdle` 的空闲判据含「缓冲非空」，而未核验缓冲被哨兵值表达为非空 → 出厂配置下**回零与点动按下去报“存在运动或非空缓冲”**。修法：`EnsureEngineeringIdle` 的缓冲判据取 `Verified && !IsEmpty`（三轴运动仍无条件拒绝），并把两类拒绝拆成「三轴仍在运动」与「运动缓冲不为空」两条文案。绘制侧保持未核验即拒绝。
- **软件停止不再因未核验缓冲被判“未确认”**（产品设计 A-19）：`IsStopped` 只在缓冲已核验时要求为空，未核验时按“TTL 关闭 + 三轴静止”确认停止并保持 `就绪`，提示分别陈述事实与配置缺口。
- **现场点按证据**（运行记录来自本机 SQLite `laser-drawing.db`，配置为随包 `machine.sample.json` 复制出的未核验 `machine.json`）：
  - `HomingStarted｜就绪｜已向真实控制器下发 X 轴回零命令；请等待状态位确认。` —— 出厂配置下回零可用。
  - `JogStarted｜就绪｜已向真实控制器下发 X 轴 JOG+；必须使用“停止该轴”结束点动。` 之后 X 坐标由 `0.00 mm` 变为 `1547.00 mm`（模拟器确实在走），运动期间顶部的「设备工程师/维护管理员」按钮如预期变灰；随后 `EngineeringAxisStopped｜就绪｜已向真实控制器请求停止 X 轴，并强制关闭 TTL。`
  - `Stopped｜就绪｜已确认软件停止：TTL 已关闭，三轴已停止；运动缓冲状态未核验（请在 machine.json 中确认缓冲语义）。` —— 状态是**就绪**而不是状态未知，且之后没有再出现 `AutoConnected`（第一轮里停止后的多余重连已消失）。
  - 「进入预检」被拒绝，预检结果两行红字：「X/A/B 伺服回零未完成。」与「运动缓冲状态未核验：请在 machine.json 中确认缓冲语义；核验前软件不会假设缓冲为空。」，「开始本次演示」保持禁用 —— 即“不可以开始绘制”。
  - 批量演示：`BatchStarted｜就绪｜批量演示开始：1 张图，循环 关闭，图间间隔 5 秒。` → `BatchStopped｜就绪｜“五角星”预检未通过：X/A/B 伺服回零未完成。`，同样**没有**跟随多余的重连事件。
- 文案复核（工程页实时可见）：伺服回零页提示「回零由伺服本身完成，程序只下发指令并读回状态。未回零不阻止回零与点动，但会阻止进入预检与开始绘制。」「回零状态位：未配置（未配置时不回报回零完成，预检因此不会通过）」；手动动作页提示「点动属于高风险运动，会真实移动轴。未回零仍可点动，但会阻止进入预检与开始绘制」与详情行「点动：可用（未回零时禁止绘制）」；维护页「运动缓冲：未核验 · 容量 512」。
- Automated evidence: 新增 `ZMotionControllerTests.Homing_and_jog_stay_available_before_the_motion_gates_are_frozen`（未冻结配置下回零/点动可用、预检仍拒绝）与 `..._are_still_refused_while_an_axis_moves_or_the_queue_is_known_full`（已核验非空或轴在运动时照旧拒绝），另有停止与批量两例（`Stop_reaches_ready_on_an_unverified_buffer_instead_of_declaring_unknown`、`A_finished_batch_leaves_the_session_ready_on_an_unverified_buffer`）；全量 244 项在 Debug 与 Release 下通过。
- Behaviour worth noting for QA: 未核验缓冲下「回零 + 点动」是可用的排查手段，但**不允许开始绘制**；要让设备进入可绘制状态，必须先在 `machine.json` 中确认缓冲语义（`bufferStateVerified`）并确认回零状态位映射（`homedStatusMask`）。

## 第三轮：点动改为相对定位（2026-09-19，真实控制器路径实测）

现场反馈「确定一下点动最大步进是不是不对，有的不动作，有的动作超了」。逐轴按住实测后确认：**限值口径本身失效**——行程上限由 100 ms 状态读回周期判定，而不是由运动携带。

- **实测（Debug + `zsimu`；位移取自手动动作页的伺服坐标，记录取自 `laser-drawing.db`）**
  - 同一个 X 轴 JOG+ 按钮、同一个 1.00 mm 预算连按五次，界面坐标位移为 +1.00 / +2.00 / +1.00 / −6.00 / 0.00 mm，记录里写的是 1.000 / 1.000 / 0.000 / 6.000 / 0.000。第 5 次就是「不动作」，第 4 次是 6 倍超程。
  - 把预算改成 20.00 再按：只走 13.00 mm（比 1.00 预算那次还小）。
  - A 轴 +1.00°、B 轴 +2.00°（预算同为 1.00）；现场那轮运行记录（rowid 179–339）分布一致：X 轴 0–7 mm、A/B 轴 0–2°。
  - 每条 `JogStarted` 与 `JogLimitReached` 相隔只有 106–200 ms，即**一个读回周期**，与预算无关。
  - 根因：默认预算 1.00，而 `PredictStoppingDistance` 的提前量本身就有 15 mm（X 轴点动 100 mm/s、减速 1000 mm/s²），第一次读回就满足「已移动 + 提前量 ≥ 上限」，轴被立刻停掉；真正决定位移的是「一个周期走了多远」。记录里的「本次实际移动」还偏小：它取停止前最后一次快照、停完不再复读，而轴仍要减速滑行。
- **改法**：一次按下 = 一次**单轴相对定位**（`ZAux_Direct_Single_Move`，行程 = 锚点 ± 点动最大步进），控制器走完自行减速停住；协调器只做「到达终点 / 提前停住」两种结束判定。提前松手仍由 `ZAux_Direct_Single_Cancel` 立即停住，停在半程。
- **实机改错**：`ZAux_Direct_Single_MoveRel` 不是 SDK 的导出名（`zauxdll.dll` 里没有这一项），真正的入口是 `ZAux_Direct_Single_Move`。不核导出表就发货，第一次按下会抛 `EntryPointNotFoundException`。核对结果：`ZAux_Direct_Single_Move`、`_MoveAbs`、`_Vmove` 均存在，`_MoveRel` 不存在。
- **界面端到端验证（现场按按钮，改版后的产物）**：设备工程师身份在手动动作页逐轴按下，运行记录 379–398（16:03:40–16:03:58）共 **11 次** JOG 全部为 `已达点动最大步进距离 1.000（本次实际移动 1.000）`——X/A/B 三轴、加减两个方向、预算都是 1.00，**11/11 位移等于设定值**；同一预算在旧口径下的分布是 0.000–7.000 mm。
- **模拟控制器验证**（用生产类直连 `zsimu`；该轮的 computer-use 会话已结束，界面按钮路径由上述现场 11 次与视图模型测试共同覆盖）：
  - 整步：`step 8.00: 27.000 -> 35.000 travel 8.000 auto=True 已达点动最大步进距离 8.000（已移动 8.000），按住动作自动停止`；`step 3.00: 35.000 -> 38.000 travel 3.000`——位移与设定值一致，且会话自行结束。
  - 提前松开：预算 2000、按住 120 ms 后松开 → 只走 14.00（`auto=False`，原因「已松开按钮」）。
  - 小数步进会落在整脉冲上（`2.5 → 41.000`、`0.4 → 41.000`、`4.6 → 46.000`）：`?UNITS(0)` 返回 **1**，即模拟轴运行在「1 单位 = 1 脉冲」的栅格上，与软件无关；实机 `UNITS=729444` 时 1.00 mm = 729444 脉冲，不存在这种量化。这台模拟器的软限位是 `±200000000`，因此「撞软限位提前停住」这一支只能由单元测试覆盖。
- **连带清理**：删除 `PredictStoppingDistance`、`SpeedOf`、`HoldMotionState.ReadbackInterval`（都只为读回判定服务）与 `AxisMotionLimits.Decel`（仅为提前量而加）；`EngineerViewModel` 删除从未绑定到任何按钮的 `JogAxisCommand`——它是无界连续运动的唯一入口，`ZAux_Direct_Single_Vmove` 因此在生产路径上不再被调用。
- Automated evidence: 全量 **283 项**（Application 253 + Domain 30）在 Debug 下通过。`HoldMotionTests` 的点动用例改写为「按下即下发等于步进的相对位移 / 到达即结束会话 / 停在半程另记一条 / 尚未起步的那一拍不结束会话」；`ZMotionControllerTests` 断言下发的是 `SingleMove` 距离、且 `SingleVmove` 不再被调用。
- 到达判定窗口随行程缩放（`min(0.05, 步进/2)`）：否则 0.01 mm 这种比容差还小的步进会被判成“已在终点”而在起步瞬间被取消（729444 脉冲/mm 的轴上 0.01 mm 仍是一段真实位移）。
- Behaviour worth noting for QA: 步进为 0 仍拒绝按下（按钮禁用并说明原因）；小数步进在 `UNITS=1` 的模拟器上会被量化到整脉冲，实机不受影响；撞软限位时记录为「点动提前停止：…未走满点动最大步进」，那是提示而非失败。

## QA round — DWG 直接导入与导入后保存入口（2026-09-20）

- **需求来源**：用户导入 `doc/测试样例/test.dwg` 被 `ART-DWG-REQUIRES-ADAPTER` 拒绝（"我想要导入这种格式"）→ 要求软件直接支持 DWG；随后导入成功但报告"没有保存了"。
- **DWG 支持**：`LaserDrawing.Import` 引入 ACadSharp（MIT，纯托管，net8.0 无传递依赖），`DwgArtworkSource` 把 DWG 转录为 ASCII DXF 文本后交给既有文本解析路径，因此单位规则、实体白名单、弦高容差与 `DxfSourceSnapshot` 重离散仍只有一份实现。导入只取模型空间（`67=1` 的图纸空间实体报 `ART-PAPER-SPACE` 后跳过）；容器解码失败报 `ART-DWG-PARSE`，解析器自身的解码失败报 `ART-DWG-NOTICE`。
- **顺带修掉的两个真实缺陷**：①平面判定原来用精确 `== 1` 比较法线，真实文件里的 `0.9999999999999998` 会被判成三维并整条丢弃——`test.dwg` 因此丢了 21 个椭圆（0.3–2 mm 小圆角），改为 `1e-6` 容差后轮廓数 6773 → 6794；②图纸空间实体此前会被当成图案几何，现在整份报告一条 `ART-PAPER-SPACE` 并跳过。
- **实测量（产品代码，非临时验证代码）**：导入 6794 条轮廓 / 16565 点 / `IsUsable=True`，28 条问题全部是 `ART-ENTITY-SKIPPED`（2 个 INSERT 与其 ATTRIB，即标题栏与 Logo 块）；演示配方 73 个缓冲块 / 36949 条指令 / 715.7 s，精细 871.0 s；重新离散 19589 点。`test.dwg` 是机械零件图而非装饰图案，"能导入"不等于"适合演示"。
- **边界**：块引用不展开（画在块里的图案会导入成近乎空白，已在产品设计 18.1 与技术设计 §21 U-17 登记）。
- **保存入口消失的根因**：左栏外层 Grid 是 `Auto` / `*` 两行，`Auto` 行的导入问题列表不封顶，`test.dwg` 的 28 条问题把它撑高，把 `*` 行的「保存到图案库」与已保存图案整体推到窗口外——复现时按钮位于 Y=1645（窗口高 920），既没被禁用也没被隐藏，只是排在视口之下。修法两步：①问题列表封顶为固定高度可滚动区；②自定义图案面板改 `VerticalAlignment` 拉伸并内套 `ScrollViewer`——只做第一步时，窄视口下面板自身边界虽在窗口内，其内容仍溢出到 Y=740 而不可达。
- **保存禁用原因与状态行（2026-09-20 第二轮反馈）**：用户报"我选择自定义图片，会显示当前文件与已保存的内容一样"——从图案库选中一个已保存图案，`保存到图案库` 的提示却是「当前文件与已保存的“1.dxf”内容相同，已避免重复保存。」，同时状态行还留着上一次导入的「已加载 test.dwg，16565 个轮廓采样点」。根因两处：①禁用原因只按内容哈希判断，而"来自图案库"这条路径上哈希必然相等，于是永远命中"内容相同"；改为记录来源（`_customArtworkFromLibrary`），库来源说「当前图案来自图案库，无需重复保存。」；②`SelectCustomPattern` 改了 `_customArtwork` 却只通知了 `ImportIssues`、没通知 `ImportStatus`，状态行因此停在旧值；删除路径同样补齐。
- **顺带修掉的测试不稳定**：全量并行跑时 `Saved_custom_pattern_survives_a_restart_and_still_re_tessellates` 偶发失败（`PointCollection` 跨线程访问），单独跑必过、Debug 也过。根因是 `UpdatePreview` 的续延线程取决于调用方的 `SynchronizationContext`（app 里是 UI 线程，xunit 下可能是它线程池里的另一条线程），预览几何未冻结时被别的线程读取即抛「调用线程无法访问此对象」；与上一轮改动无关，属既有隐患。修法：在唯一出口 `ArtworkPreview.Create` 冻结两个输出（`PointCollection`/`PathGeometry`），预览数据不再属于任何线程。
- Automated evidence: 全量 **300 项**（Application 268 + Domain 30）在 Release 与 Debug 下通过；新增导入用例 6 条（DWG 转录导入、不可解码容器、损坏容器、舍入法线按平面接受、三条真三维仍拒绝）、界面文案 1 条（`Operator_import_hint_offers_both_cad_formats`）、渲染布局 1 条（`Import_problems_cannot_push_the_pattern_library_actions_out_of_the_panel`，1440×920 与 1160×720，覆盖已保存图案存在的情况；断言三条：保存动作在首屏内、面板在窗口内且有正高度、已保存图案可见或 `ScrollableHeight > 0` 可滚动到达——可滚动容器里"内容在视口外"是正常状态，不能用"必须在首屏"来断言）；文档测试 14 项通过且两份 docx 已重建。第二轮新增：`Selecting_a_saved_pattern_reports_its_origin_instead_of_a_duplicate`（来源区分 + 状态行刷新，撤掉修复即失败）与 `Preview_data_stays_readable_from_a_thread_that_did_not_build_it`（从线程池发起导入、在另一条线程读预览；撤掉 `Freeze()` 即失败，是确定性用例而非靠反复跑撞运气）。
- Render artifacts: `.tmp/dwg-import-qa/导入问题-保存入口-1440x920.png`、`.tmp/dwg-import-qa/导入问题-保存入口-1160x720.png`。
- Behaviour worth noting for QA: 未做界面点击式验收——用户的 VS 与可能运行中的 app 是旧构建，且应用会自动连上 `zsimu`，第二实例可能争用同一会话；按钮文案、可见性与文件过滤器由渲染测试锁定，用户需重新构建并重启应用才能看到 DWG 入口。

## QA round — 配置免登录口径、只读轴参数页与实际执行轨迹（2026-09-20 第三轮）

- **来源说明**：本节三处改动随工作区一并提交，**没有对应的截图标注评审**（前两轮的现场标注只覆盖 DWG 导入与保存入口）。方向是上一轮之后的实现收敛：放行开关要在任意构建下按配置生效、软限位的“当前生效值”要能一屏核对、界面报出的点数要反映真正下发的轨迹。因此本节的结论只有自动化证据，界面观感待用户重新构建后确认。
- **配置免登录（原“调试放行”）**：`DebugSettings.IsRestrictedWorkspaceNavigationAllowed` 不再按 `#if DEBUG` 收敛，任何构建都取 `debug.settings.json` 的值；随包发布值改为 `false`，所以**发布版默认仍要求口令登录**（用户口径“正式版本给甲方展示需要登录”不变，开发期也不必再换 Debug 构建）。开关为真时角色栏显示「配置免登录」标记（悬停说明只跳过登录页），切换角色不弹登录页，运行记录写 `RoleLoginBypassed`，标签由「角色登录（调试放行）」改为「角色登录（配置免登录）」。放行只跳过登录页：设备动作仍逐个走协调器的控制器状态、三轴静止、缓冲与运动安全校验，工程权限仍按角色审计。两份设计文档中写死“Release 忽略该开关”的旧段落保留原文并就地标注为原口径，技术设计 §21 X-05 同步为“配置生效 + 发布包默认关闭”。
- **只读轴参数页**（`AxisParameterDisplay`）：工程师工作区页签由六项变七项（轴状态、**轴参数**、伺服回零、手动动作、机构标定、工艺配方、激光控制）。逐轴显示控制器轴号、控制器读回的正负软限位、machine.json 配置范围与当前生效范围，末列是读取状态（本次成功 HH:mm:ss / 读取失败 …使用缓存 / 控制器缓存值 / machine.json 回退值 / 无可用值）；配置值只有两值均非 0 且正向大于反向时才算有效。页头按钮由「读取设备状态」改为「刷新状态与软限位」，软限位重读并入同一次 `RefreshAsync`——此前它只在预检前单独重读，工程页显示的和预检实际用的是两组值，现在同源。重读失败保留上一次成功值并标出读取时间，不放宽行程范围；`ReadSoftLimitsCore` 另外拒绝 `FS_LIMIT ≤ RS_LIMIT` 的读回并记为失败，避免把明显异常的限位当成权威值。伺服回零补 `CanHomeAxis`/`HomeAxisBlocker` 门禁（需工程师身份、已连接且不在批量演示中）。该页只读，不含写入、在线应用或写回 machine.json 的入口。
- **实际执行轨迹与点数**：`PlanSnapshot.ExecutionContours` 记录每个轮廓最终下发的纸面执行点（首点 + 各段终点，闭合轮廓含闭合点），`ExecutionPointCount` 为总数。预检通过后预览改画执行轨迹，预检作废或撤回时恢复导入/布局轮廓；绘制尺寸行给出「轮廓顶点 N」与「实际轨迹点 N」（预检前为「实际轨迹点待预检」），运动计划文本给出「SP 前瞻 50 段 · 实际轨迹点 51」，批量预检结论与批量演示状态行同样带实际轨迹点数。内置星形改为显式闭合轮廓（10 个顶点 + 闭合点），图案卡由「N 个轨迹点」改为「轮廓顶点：N」，图案库条目改为「N 个轮廓采样点」。
- Automated evidence: 全量 **300 项**（Application 270 + Domain 30）在 Debug 下通过，构建 0 警告 / 0 错误（用 `-p:UseAppHost=false`，用户可能正在运行 app）。本轮相关用例：`Restricted_workspace_navigation_setting_is_applied_in_every_build`（原有 `#if DEBUG` 分支断言删除）、`Read_only_axis_parameters_show_the_limits_used_by_inverse_kinematics_and_their_source`（模拟控制器 X 轴 ±59.5/61.25，断言三列取值与「本次成功」）、`Failed_refresh_identifies_cached_controller_limits_instead_of_calling_them_current`、`Homing_buttons_require_an_engineer_and_a_connected_controller`、`Star_precheck_displays_the_final_subdivided_execution_trajectory`（闭合星形 10 顶点、实际轨迹点 51、作废预检后回到 10 顶点与「待预检」）、`Plays_every_image_in_order_and_stops_after_the_last_one`（状态行含「4 个实际轨迹点」）、`Nonlinear_projection_is_subdivided_to_meet_tolerance`（`ExecutionContours` 首末点与下发段一致、点数 = 开启 TTL 的指令数 + 1）。文档测试 14 项通过且两份 docx 已重建。
- Behaviour worth noting for QA: 免登录开关的有效范围变了——**发布包默认值是 `false`**，需要免登录时改 `debug.settings.json` 并重启；不要再按“Release 一定忽略该开关”的旧说明判断行为。轴参数页的排布、页头「配置免登录」标记与闭合星形轮廓本轮没有做界面点击式验收。

## QA round — 纸面设置记住为默认值（2026-09-24）

- **需求来源**：现场在操作员页截图上圈出右栏「纸面设置」，要求把当时填写的 `Dp 1000.00 mm / W 210 mm / H 297 mm / Xc 75 mm / ΔZ 0.00 mm` 做成默认值。原实现把默认值硬编码在 `OperatorViewModel` 字段初始化里（`1000.00 / 800.00 / 600.00 / 0.00 / 0.00`），每次启动都回到 800×600，操作员每天要重填一遍。
- **做法（两层）**：①新增 `PaperSetupConfiguration` / `PaperSetupStore`（用户目录 `paper-setup.json`，只经 `ITextFileStore` 端口读写，与播放清单、图案库同一约定），`IPaperSetupStore` 从 `App.xaml.cs` 经 `MainWindowViewModel` 注入 `OperatorViewModel`；五个输入框开机取该文件，每次改动若整组参数可用就落盘，于是「这次填的就是下次的默认值」。②随包默认值改为截图里的 `1000.00 / 210.00 / 297.00 / 75.00 / 0.00`，只用于首次运行（文件不存在或损坏）。
- **保留原文**：`paper-setup.json` 存的是输入框里的十进制原文（不做两位小数归一化），下次启动原位回填，操作员看到的还是自己敲的内容（截图里的 `210`、`297` 与 `1000.00` 混用即现状）。
- **不落盘的输入**：`TryParse` 复用领域 `PaperSetup.Validate` 的规则（纸面距离 500–2000、W/H 大于 0、Xc 在 ±75 内、全部有限数值）。清空、`1,2` 这类逗号写法、超范围的中间态都不覆盖上一次可用设置——否则「输到一半」会成为下次启动的值。文件损坏时回落随包默认值，并把「纸面参数读取失败…」显示在预检结果 / 页脚消息区，不静默。
- **发现的一个真实约束**：结构模型（`CalibratedKinematicsModel`）下每个绘制点的 `X` 恒等于 `Xc`（A/B 两轴负责扫描纸面），而协调器把 X 软限位额外扣掉 2 mm 安全裕量。随包默认 `Xc=75` 与 `machine.json` 的 X 正向软限位 `75` 冲突，预检会以「轨迹或空移超出软限位：X -73.00~73.00 mm…」拒绝。这是默认值与轴限位的相互作用，不是本轮引入的缺陷：现场若确实要用 `Xc=75`，需由 RTSys 放宽 X 软限位；否则把 `Xc` 调到 ±73 以内（改一次即被记住）。已由 `Shipped_paper_default_needs_Xc_inside_the_X_travel_before_the_precheck_passes` 锁定这一对行为（默认拒绝、调到 0 后通过）。
- Automated evidence: 全量 **334 项**（Domain 30 + Application 304）在 Debug 与 Release 下通过，0 警告 / 0 错误。新增 `PaperSetupStoreTests` 五例：首次运行落盘并返回随包默认值（真实临时文件，走 `FileTextStore`）、随包默认值可被操作员页接受、往返、损坏 / 越界 / 逗号写法回落并给出原因、拒绝写入不可用设置；视图模型三例：首运行默认值与编辑后重启默认值、不可用输入不覆盖已存默认值、损坏文件回落并在页脚提示。原 `Star_precheck_displays_the_final_subdivided_execution_trajectory` 改为显式钉住纸面（`1000 / 800 / 600 / 0`）——它断言的是小线段化的点数（51），原本隐式依赖随包默认值，改默认值就会连带改变它，与其测试意图无关。
- Behaviour worth noting for QA: 纸面输入在批量演示运行期间是禁用的，因此不会出现「运行中改纸面把默认值改掉」；`paper-setup.json` 在首次启动后才出现，现场想恢复出厂默认就删掉它再重启（已写入部署说明 §5 / §8）。本轮没有做界面点击式验收，也没有重建两份设计文档 docx（本机没有 python-docx，`python -m unittest discover -s tests -p "test_*doc.py"` 需要它才能重建与校验；工作区里 docx 本来就落后于 md）。
