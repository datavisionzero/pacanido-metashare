# Web design guide

These rules apply across Metashare. The [product vision](../Vision.md#web-interface-and-navigation) covers individual workflows.

## Page layout

- Design for desktop first. Keep common tasks usable on tablets and reading easy on phones.
- Use the [shared components](../web/src/components/) and [design tokens](../web/src/styles/tokens.css). Reserve the warm accent for the main action in each area.
- Put the page title in the header once. Use short English labels. Put optional guidance behind Help and keep errors and consequences visible.

## Lists and actions

- **Show the list first.** Offer a visible action such as **Create invitation** or **Add video** to members who can add entries. Never push results down with a form.
- **Open the form on request.** Use a right-hand [panel](../web/src/components/FormPanel.tsx) for a single submission. Use a dedicated page for multiple steps, drafts or previews. Keep actions visible while fields scroll.
- **Keep filters compact.** Keep search, phase and sorting visible. One extra filter stays inline. For two or more, **Filters** opens a right-hand panel. Apply changes together and show removable conditions above the results. **Clear filters** keeps search, phase and sorting.
- **Preserve context.** On return, restore the query, filters, sort order, page, scroll position and focus.
