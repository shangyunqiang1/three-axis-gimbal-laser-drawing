# Design QA

## Comparison target

- Source visual truth: `design-reference-option-2.png` (1440 × 1024 Image Gen option 2).
- Implementation screenshot: Codex in-app Browser capture of `http://127.0.0.1:4173/` at the matching 1440 × 1024 desktop viewport (browser-rendered, default operator state, captured 2026-09-03).
- Density normalization: both compared at the 1440 × 1024 desktop design target; browser chrome excluded from the visible app region.
- State: “演示操作员”, “五角星” selected, default paper parameters, preflight not yet run.

## Full-view comparison evidence

The implementation preserves the selected design’s major structure: three-step workflow at the top, pattern library on the left, a centered trajectory canvas, paper settings on the right, a compact always-visible software-stop boundary, and a status strip above the work area. The requested ΔV copy reads `ΔV（上下偏移）` with an `mm` unit.

Focused review was required for the paper-parameter area and persistent stop boundary because they contain safety-critical copy and the user’s earlier correction.

## Findings

No actionable P0/P1/P2 differences remain for the selected operator-home direction.

### Required fidelity surfaces

- Fonts and typography: a Windows-friendly Chinese UI stack, semibold task labels, and lighter supporting copy recreate the clear desktop hierarchy. No truncation in the target-state labels.
- Spacing and layout rhythm: the selected design’s left library / central canvas / right parameter sheet arrangement is retained, with a broad central work area and distinct workflow bar.
- Colors and visual tokens: warm white surfaces, cobalt primary actions, green verified states, slate text, and amber boundary copy map consistently to the source’s intent.
- Image quality and asset fidelity: the selected five-point trajectory is a generated raster asset placed in both the main canvas and pattern list. It has a warm white background and cobalt line treatment; no handcrafted SVG or CSS drawing is used as an asset substitute.
- Copy and content: labels use X/A/B, `Dmeas`, `D（计算值）`, `W/H`, `Xc`, and `ΔV（上下偏移）`; the stop control explicitly says `软件停止（非急停）` and does not claim hardware-stop protection.
- Accessibility and interactions: form fields have associated labels; the selected pattern, preflight transition, start simulation, role switcher, engineer tabs, admin sections, and stop notice are keyboard-reachable native controls.

## Interaction evidence

- Updating `Dmeas` to `1200.00` immediately updated the read-only calculated `D` to `1200.00`.
- `进入预检` revealed all five mock readiness checks and exposed `开始本次演示`.
- Both “设备工程师” and “维护管理员” role switches rendered their distinct task areas, tabs, and mock actions.

## Comparison history

1. Initial implementation used a gearbox trajectory, which diverged from the selected option’s simple star canvas. It was replaced with `public/assets/star-trajectory.png`, and the default pattern set was aligned to the selected direction.
2. Rechecked the browser-rendered default operator state at the target desktop viewport. No P0/P1/P2 issue was found.

## Follow-up polish

- [P3] Generate distinct raster trajectories for the remaining four pattern thumbnails if their individual visual identity becomes important in the next design pass.

## Final result

passed
