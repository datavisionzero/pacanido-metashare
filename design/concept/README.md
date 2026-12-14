# Metashare UI direction

Use this sketch when building the first React screens. The [product vision](../../Vision.md#web-interface-and-navigation) governs behavior and permissions. The dimensions below are starting points for the design.

![Contributor browsing the fictional Framehouse catalog on a desktop](catalog.webp)

Open [index.html](index.html) directly in a browser. Keep the adjacent artwork and [share mark](../share/share.svg) in place. No build or server is needed.

- Switch between grid and table, sort by title, or filter by **No file versions**.
- Compare **The Far Shore** with **The Clearing**. The first has three versions. The second offers **Add first version**.
- Open the account menu and choose **Preview empty share**. Try **Add the first video** with just a title, then **Preview changes**.
- Narrow the window to compare the desktop layout with tablet and phone reading views.

Framehouse is a fictional share seen by a Contributor. This study opens on Browse to show the visual language. The application opens on Home and starts empty. Keep the example identity, records, images, local filtering, and preview controls inside this directory. The sketch illustrates selected states. It has no authentication, file handling, persistence, or publication.

## What to carry into M1

**Keep the catalog easy to scan.** Align titles and studio lines underneath the artwork so their contrast stays consistent across covers. Place the version count at the right of the title. Keep technical information and editing actions on the record. Default to the compact table when artwork is disabled and omit its thumbnails. Retain the title link when an image is missing.

**Give each decision one clear action.** Use a solid amber button for Add on Browse. Make it quieter when a record or form has a more important action. In a long editor keep save status, Save as Draft and Preview changes in reach. Label the final decision Submit for review or Publish now and explain its effect before the member acts.

**Start with real empty states.** Show the share name and logo. Offer Contributors a title-only first video. Give Readers a short explanation and Administrators an invitation shortcut. Hide unused sections and zero totals. Keep a filtered list with no matches distinct from an empty share.

**Reuse the same hierarchy for review.** On desktop, align published and proposed values in two columns with shared field labels. Show changed fields first. Use text labels alongside color and keep the affected records visible next to the decision. Put reviewer and administrator tools in separate navigation groups for eligible members.

## Visual values

| Element | Starting value |
|---|---|
| Background, navigation, controls | `#101114`, `#15161A`, `#17191E` |
| Divider, hover | `#2C2E35`, `#25282F` |
| Primary and secondary text | `#F5F5F6`, `#A4A8B2` |
| Action, label on action, selection tint | `#FFB659`, `#241A0C`, `#362B20` |
| System sans | 30 px page heading, 19 px section, 16 px title, 14 px body, 13 px metadata |
| Desktop frame | 226 px navigation, 72 px header, about 32 px content inset |
| Grid | Four columns at 1360 px, 18 px column gaps, 24 px row gaps, landscape covers near 1.65∶1 |
| Controls | 36–40 px height on desktop, 8 px corners, 18 px outline icons, visible 2 px focus ring |

At tablet widths fold navigation into the menu and move filters into a panel. Around 390 px, give search its own row, keep two covers across and stack record details. Preserve access to notifications and contribution status. Use labeled controls for unfamiliar actions and accessible names and tooltips for familiar icons.

Check the first implementation against the [first-time member tasks](../../Vision.md#feedback-and-usability-checks) and [M5 acceptance cases](../../docs/Acceptance-Criteria.md#m5-community-experience). This design review does not establish workflow coverage.

<details>
<summary>Sample artwork and generation prompt</summary>

The built-in image generation tool produced the fictional stills in [covers.webp](covers.webp) as a single sheet. The study crops the sheet in CSS. Production artwork follows the [image policy](../../Vision.md#identity-and-images).

```text
Create a single edge-to-edge rectangular contact sheet of TWELVE separate gorgeous cinematic film stills for imaginary indie movies. Strict uniform grid: FOUR columns, THREE rows of identical-sized landscape frames, full bleed, ZERO gaps, ZERO margins, no lines, no borders. Overall wide canvas 2:1, each individual photograph 3:2 landscape. Absolutely NO text, no typography, logos or captions. Each cell has the striking simple composition of an art-house movie poster, a distinct palette, bold readable focal point, tactile realistic 35mm film texture and evocative lighting. All persons are fictional fully clothed adults.
Top row left to right: (1) tiny lone hiker wearing bright orange jacket seen from behind on black volcanic beach looking at towering misty Iceland sea stacks, steel teal waves and foam. (2) Dramatic close-up profile of a young adult woman with short black hair on a Tokyo tram at night in vivid vermilion and indigo neon reflections. (3) Sunlit pale yellow vintage car alone on a golden desert highway with red mesas in distance, pale warm sky. (4) white suited astronaut floating alone above the glowing curved blue limb of planet earth, black space.
Middle row: (1) a small luminous wooden cabin in deep pine forest shrouded in green fog, (2) an atmospheric lone ballet dancer in long billowing scarlet dress, warm coral stage lighting, dark burgundy background, (3) close-up weathered older fisherman in mustard raincoat and knit cap on a boat at sea, stormy pale blue daylight, (4) minimalist white Mediterranean modernist house with arch and turquoise swimming pool in hard sunlight.
Bottom row: (1) huge burnt orange setting sun and camel caravan silhouettes in golden dunes, (2) a classic diner at night with glowing pink neon strips and purple sky, (3) cinematic close portrait of adult Black jazz trumpeter in dark suit playing in amber backlight on smoky stage, (4) a little red train crossing snowy alpine mountains in winter daylight.
Ensure exactly 4 across by 3 down in perfect alignment. No text.
```
</details>
