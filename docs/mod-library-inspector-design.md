# Mod library inspector design

The inspector follows the order in which a player makes a decision. It names the selected mod, surfaces possible parent relationships when there is evidence to review, exposes component staging, then shows the preview gallery. Inline and docked details share one template. A warning-colored edge identifies a relationship requiring review, alongside a text heading and the actual evidence. Component roles and package source labels sit with their controls and wrap as the pane shrinks.

An artwork-first surface is useful for browsing visual mods. It made the controls jump vertically as galleries changed length. A separate wide evidence table would align the roles at full width, with little space for readable names in the 240-DIP dock. The selected hierarchy keeps relationship decisions and staging near the top and lets names wrap without adding a second layout system.

Reuse semantic brushes and typography from `App.xaml`. Use data and the task order to determine layout and emphasis. Preserve meaning across selection, docking and resizing, and use text alongside color for consequential states. Add a source contract when hierarchy, commands or accessible names would be easy to regress. Packaged desktop verification should cover long names, a suggested parent, a mod without images, inline and minimum-width docked layouts, keyboard focus and high-DPI scaling.

The [Toolbox design review method](https://github.com/fengie/heaven-toolbox/blob/c49166daa37e2040ca335664f0660417d6c8c27a/tools/app-platform/DESIGN_REVIEW.md) supplies the reusable workflow. Booksite applies it to a print-style chapter index. Manager fixes its inspector order in the shared native template so actions stay predictable between layouts.

- [Windows commanding guidance](https://learn.microsoft.com/en-us/windows/apps/design/basics/commanding-basics)
- [WCAG 2.2 keyboard and focus principles](https://www.w3.org/TR/WCAG22/)

## Component staging rows

Align the staging checkboxes in a fixed-width rail beside wrapping labels, roles and package sources. Continue the rule between rows so the eye can follow the selected component’s context. Keep a single native checkbox per component and let the text column use the remaining width. The shared template gives inline and docked details the same order and spacing.

Individual tiles would give each component a stronger visual identity while increasing repeated framing and narrowing long names. A compact unruled list is quick to scan for short names, with weaker grouping once a source label wraps. The ruled list separates components through alignment and spacing. It uses a system separator brush and retains native focus and input behavior. The source test verifies the rail, column, accessible control name and binding. The native WPF fixture loads the docked production template and verifies checkbox alignment, accessible names, staging and label wrapping at the minimum and default dock widths. Packaged keyboard and high-DPI verification remain open.

- [Nielsen Norman Group on visual hierarchy](https://www.nngroup.com/articles/visual-hierarchy-ux-definition/)

Each relationship action exposes both the action and its candidate parent as its accessible name. A title alone identifies the parent but leaves the announced button’s purpose unclear. The visible command stays short, and the native layout test checks that the relationship action appears above component staging at both dock widths.

Each parent candidate occupies a ruled row containing its name, evidence and attach command, in that order. The relationship heading is exposed to assistive technology. Shared rules and spacing give candidates a visible boundary when evidence wraps. A compact unruled list can make one candidate’s action look like the start of the next candidate. The native fixture checks two candidates, including the gap between each candidate’s title and command, command identity and the order before staging.

## Artwork disclosure

Keep the preview gallery as a single native disclosure below the component work. Show the control only when artwork exists. A permanent gallery makes artwork easy to find and expands the pane even while the user is staging parts. A separate gallery tab saves space and adds navigation. The disclosure puts inspection one action away, keeps the staging layout independent of image counts, and uses the native expand/collapse action for assistive technology. Image dimensions and the shared inline and docked template retain the existing layout rules. The chosen expansion state belongs to the current library row. Switching to a different package starts with that package’s own state, and returning to the earlier row restores its choice.

- [NN/g on progressive disclosure](https://www.nngroup.com/articles/progressive-disclosure/)
- [Windows guidance on expanders](https://learn.microsoft.com/en-us/windows/apps/design/controls/expander)

## Staged choice within each row

The toggle fills the control rail and has a minimum height of 32 DIPs. A staged label gains weight next to its native checked state. The same rows, order and commands persist as a player stages and unstages parts. Grouping staged rows above the rest would make the selected set easier to scan but would move the next control during keyboard use. A status pill would take space away from the component name. The native template check toggles through UI Automation and verifies the binding, weight and geometry at both dock widths.

Windows checkbox guidance supports making independent selections and committing them separately. VS Code source control illustrates the benefit of separating staging from a commit, with separate staged and unstaged groups. The inspector keeps the package's existing component sequence so players can compare nearby variants through repeated changes.

- [Windows checkbox guidance](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/checkbox)
- [VS Code staging and commit workflow](https://code.visualstudio.com/docs/sourcecontrol/overview)

The component rail uses the existing app focus color when its checkbox receives keyboard focus. Only the rail color changes, so labels, checkboxes and their click targets stay in place. The native WPF fixture verifies that each checkbox is an enabled tab stop at both dock widths, and the XAML contract checks that the focus trigger changes only the brush. Use the same layout rule when extending the inspector and confirm the complete tab sequence in the installed app.

- [Microsoft WPF focus overview](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/focus-overview)
