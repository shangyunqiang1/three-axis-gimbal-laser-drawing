# Design QA

## Comparison target

- Source visual truth: `design-reference-option-2.png` (1440 × 1024 Image Gen option 2).
- Implementation screenshots: Codex in-app Browser captures of `http://127.0.0.1:4173/` at the desktop viewport (browser-rendered operator default, engineer axis status, axis settings, servo homing, manual actions, process recipe, and laser-control states; captured 2026-09-03 in the local Browser).
- Functional content reference: `doc/参考项目/Demo2-综合运动/WindowsFormsApplication1/WindowsFormsApplication1/main.cs` and `main.Designer.cs`. These files inform fields and behavior only; their WinForms visual styling is intentionally not a design reference.
- Density normalization: the established visual comparison used the 1440 × 1024 desktop design target. The final engineering-state regression check used a 1280 × 720 CSS viewport at device-pixel-ratio 1 (1280 × 720 capture); the page measured 1265 px of content width after the scrollbar and 982 px of scrollable height.
- States: “演示操作员” default; “设备工程师” axis status; EtherCAT axis settings; servo homing with a custom zero value; manual actions with X/A/B selection; soft limits; mechanism calibration with DH parameters and paper-distance correction; process recipe without laser delay; and laser output selection.

## Full-view comparison evidence

The implementation preserves the selected design’s major structure: three-step workflow at the top, pattern library on the left, a centered trajectory canvas, paper settings on the right, a compact always-visible software-stop boundary, and a status strip above the work area. The vertical offset reads `ΔZ（上下偏移）` with an `mm` unit.

Focused review was required for the paper-parameter area, persistent stop boundary, engineer axis table, axis-settings editor, servo-homing controls, manual-action controls, process recipe, soft-limit editor, and laser-control output selector because they contain device-specific terminology and actions.

## Findings

No actionable P0/P1/P2 differences remain for the selected operator-home direction.

### Required fidelity surfaces

- Fonts and typography: a Windows-friendly Chinese UI stack, semibold task labels, and lighter supporting copy recreate the clear desktop hierarchy. No truncation in the target-state labels.
- Spacing and layout rhythm: the selected design’s left library / central canvas / right parameter sheet arrangement is retained, with a broad central work area and distinct workflow bar. New engineering forms use the same card, field, button, and spacing rhythm rather than copying the dense WinForms grid.
- Colors and visual tokens: warm white surfaces, cobalt primary actions, green verified states, slate text, and amber boundary copy map consistently to the source’s intent.
- Image quality and asset fidelity: the selected five-point trajectory is a generated raster asset placed in both the main canvas and pattern list. It has a warm white background and cobalt line treatment; no handcrafted SVG or CSS drawing is used as an asset substitute.
- Copy and content: labels use X/A/B, `纸面距离`, `W/H`, `Xc`, and `ΔZ（上下偏移）`; the calculated-D row is absent; axis status exposes one `坐标` value only; the axis setting identifies EtherCAT servos; zero-value entry belongs to servo homing; “手动动作” contains only JOG controls; laser delay and TTL terminology are absent; the stop control explicitly says `软件停止（非急停）`.
- Pattern sources: the operator sidebar exposes `内置图案` and `自定义图案`; selecting `自定义图案` reveals the `导入 CAD 图` entry for DXF/DWG files.
- Accessibility and interactions: form fields have associated labels; the selected pattern, preflight transition, start simulation, role switcher, engineer tabs, axis selection, axis-parameter inputs, servo-homing state controls, JOG controls, soft-limit inputs, 0–7 laser-output selector, admin sections, and stop notice are keyboard-reachable native controls.

## Interaction evidence

- Updating `纸面距离` remains a direct front-end form interaction without a secondary calculated-distance field.
- `进入预检` revealed all five mock readiness checks and exposed `开始本次演示`.
- Both “设备工程师” and “维护管理员” role switches rendered their distinct task areas, tabs, and mock actions.
- The revised axis-status view renders `轴 / 坐标 / 运动状态 / 轴状态 / 回零状态`, then exposes motion type, command/feedback speeds, soft-limit range, and origin/limit/alarm input states for the selected axis. It still contains no absolute-coordinate or logical-coordinate fields.
- Switching axis settings from X to B changed the units from millimetres to degrees and loaded the B-axis input mapping. Editing B-axis speed to `25.00` and applying the current-axis settings preserved the new value in front-end state.
- Setting the X-axis servo-homing zero value to `1.25`, starting homing, and selecting simulated completion changed the status to `已完成` and the displayed servo coordinate to `1.25 mm`. The page explicitly states that this is a servo parameter and the program performs no coordinate conversion.
- The “手动动作” tab contains only axis selection, point speed, maximum point distance, and hold-to-run JOG− / JOG+ controls. The old calibration button and zero-value field are absent.
- The axis setting exposes a read-only `EtherCAT` servo type for X/A/B; the pulse-mode row and reference-project name are absent from the rendered UI. The process recipe contains only recipe, drawing speed, and small-segment tolerance; laser switch delay is absent.
- The “机构标定” tab exposes editable DH rows for joints X/A/B and a paper-distance correction panel. Browser verification changed the operator’s paper distance to `1234.50`; the engineering view immediately showed the same measured value and calculated `1000.00 + 1234.50 = +2234.50`.
- The laser-control selector exposed exactly `输出 0` through `输出 7`, plus effective-level selection, simulated on/off state, and a save action.

## Comparison history

1. Initial implementation used a gearbox trajectory, which diverged from the selected option’s simple star canvas. It was replaced with `public/assets/star-trajectory.png`, and the default pattern set was aligned to the selected direction.
2. Rechecked the browser-rendered default operator state at the target desktop viewport. No P0/P1/P2 issue was found.
3. The first manual-action layout stacked settings and JOG controls vertically, putting part of the control area behind the persistent software-stop notice in a shorter viewport. The settings and JOG areas were changed to a compact two-column layout.
4. Rechecked the manual-action and laser-control screens in the browser. JOG−, JOG+, both point-motion inputs, the 0–7 output selector, and the software-stop boundary are visible and usable; no actionable P0/P1/P2 issue remains.
5. Added Demo2-derived status, parameter, and homing content without adopting the reference project's WinForms layout. Rechecked the browser-rendered axis status, B-axis settings, and X-axis homing completion states; navigation, values, units, and state changes remained visible and usable with no actionable P0/P1/P2 issue.
6. Rechecked the final build in the Codex in-app Browser at its current desktop viewport. The initial status detail is below the fold but remains reachable; scrolling reveals all homing actions above the reserved bottom spacing. No console warnings or errors were present.
7. Applied the browser annotations: renamed the tab and heading to “手动动作,” removed the calibration action, moved zero-value input to servo homing, changed the servo type to EtherCAT, removed the pulse-mode row and reference-project copy, and removed laser switch delay. A narrow input-mapping column initially wrapped its labels vertically; the label/input layout was stacked and rechecked after the fix.
8. Renamed the operator distance field to `纸面距离`, then added a persistent two-level pattern-source selector. Browser verification confirmed that `自定义图案` reveals `导入 CAD 图` with DXF/DWG selection while the built-in library remains available; no console warnings or errors were present.
9. Removed the calculated `D` field and renamed the vertical offset from `ΔV` to `ΔZ`, preserving the existing paper-settings layout and input behavior.
10. Added the “机构标定” engineering tab, using the existing card and field language for a compact DH table and paper-distance correction workflow.
11. Removed the operator canvas caption `纸面坐标 U / V（mm）` while preserving the selected-pattern title and drawing preview.
12. Removed the servo-homing input-level selector, changed paper-distance correction to addition, and lifted the measured distance into shared state so operator and engineering views edit the same value.

## Follow-up polish

- [P3] Generate distinct raster trajectories for the remaining four pattern thumbnails if their individual visual identity becomes important in the next design pass.

## Final result

passed
