# Design QA — 设备工程师工作区

## Source of truth

- Visual language: `laser-drawing-demo/design-reference-option-2.png`
- Eight-tab information architecture and interaction reference: `laser-drawing-demo/src/App.jsx`
- Implementation: `src/LaserDrawing.App/EngineerWorkspace.xaml`

## Test matrix

- Viewports: 1440×920 and 1160×720 at 96 DPI.
- State: 设备工程师身份；真实控制器离线；每个标签分别被选中。
- Automated evidence: `MainWindowRenderingTests.Engineer_tabs_render_only_the_selected_task` covers all eight tabs at both viewports, verifies the selected-task marker, confirms that the three manual-laser controls exist only on 激光控制, checks the fixed 软件停止 button is inside the viewport, and rejects binding path/update errors in the role render suite.
- Render artifacts: `.tmp/engineer-ui-qa-20260914/设备工程师-*-1440x920.png` and `.tmp/engineer-ui-qa-20260914/设备工程师-*-1160x720.png`.
- Side-by-side comparison: `.tmp/engineer-ui-qa-20260914/reference-vs-laser-control-1160x720.png`.

## QA history

1. First render failed because `EngineerWorkspace` referenced a button style owned by `MainWindow`; moved the primary button style into the extracted control.
2. First visual pass placed the safety checklist above the hold controls, pushing the core interaction too far below the fold. The live status, unlock, hold, and explicit-off controls were moved ahead of the checklist.
3. Safety review found that a confirmed TTL-ON snapshot could be mistaken for an unsafe pre-start state during refresh. Active-session and armed-session validation are now separate.
4. Safety review found no persistent visual treatment for an unconfirmed OFF readback. Added a red persistent fault-lock alert and coordinator-level motion rejection.

## Final result

- **Passed:** eight-page task separation, contextual guidance, offline blocker, native tab selection, 1440×920 and 1160×720 rendering, fixed software stop visibility, and normal laser-control layout.
- **Passed:** manual-laser controls are visible without scrolling at 1440×920; at 1160×720 the page remains vertically scrollable while the global software stop stays fixed and visible.
- **Passed:** full solution build has zero warnings/errors; all 189 tests pass (29 domain + 160 application/UI/device).
- **Blocked from physical QA:** real TTL ON/OFF and failure-lock screenshots require a connected, P0-approved ECI3428 test rig. The simulator intentionally refuses physical manual laser activation and never fabricates an ON readback.
