# LabelForge: Brady label app for slides and tubes

An Android app (.NET MAUI, C#) that prints lab labels on a **Brady M211 or M511 on continuous tape** through Brady's
official C# SDK (`BradyCorp.Maui.SDK`). It runs on Android 8 or later: phones, tablets (it is used on a 7" Android 14
tablet), or a phone docked to a monitor and keyboard. Templates and conditions (the modules templates are built from)
are JSON files; the input form is generated from them, and both can be made in the app. Shared work lives in GitHub
repositories, and label details can be sent to a desktop program over an encrypted Bluetooth link (lablink).

## What it does differently from the stock app (tape saving)

| Waste source | What LabelForge does |
|---|---|
| Lead-in/trailer per label | A whole batch is drawn as **one continuous strip** and sent as one job, so the lead-in is paid once. A dashed cut line at the start of every label (`cutGuides`: `line`, the default; or `ticks`, `dashed`, `none`) shows where to cut with scissors; the first one also marks where to trim off the printer's blank lead. |
| Labels longer than needed | **Auto length**: each label is only as long as its text plus a 0.6–0.8 mm margin, within the template's min/max. A **condensed font** and a **max text size** keep labels short (tape width is already paid for; length isn't). |
| Misprints and typos | **Live preview** of every strip while you type; form validation (ranges, required fields, max length); a **2000-label ceiling**; and a confirm dialog that shows the first and last label and the tape estimate. |

Every print run starts with about 9 mm of blank tape on the M211: the distance from the printhead to the cutter (the
printer cuts the previous run's last label there). It can't be printed on, so LabelForge sends a whole batch as one job
and pays it once per run. Since 1.0.12 strips of different lengths share that one job too (Brady sizes each picture
from its own shape); only with *Send explicit size* on does each length need its own job, and then strips that differ
by less than one lead are padded to share one.

You still choose where the printer's cutter cuts (`cutBetween`): `none` (one strip), `each`, or a
repeat axis (for example one strip per condition, so each set of tubes stays together).

In the tests, 9 slide labels came to **125–151 mm of printed tape**, depending on the font (the phone uses
Roboto Condensed). Printing them as one 25.4 mm label per job takes about 229 mm plus nine lead-ins. The on-screen
estimate uses the lead-in you measure (Printer tab).

## Repository layout

```
templates/                 built-in templates (organoid slide, tracked slide and tube, calibration), bundled into the APK
  examples/                more templates to import (standard slide, 1.5 ml tube)
conditions/                built-in conditions (stains, sections, panels, cell line, organoid type and age,
                           virus infection, treatment), bundled into the APK; examples/ has more to import
src/LabelForge.Core/       schema, conditions, validation, batch expansion, layout, strip planning, QR content,
                           library flags (no dependencies)
src/LabelForge.App/        MAUI app: generated form, preview, editors, printer, scanner, GitHub libraries, lablink
  Services/BradyPrinterService.cs   ← the only file that calls the Brady SDK
  Services/GitHubLibraryService.cs  ← GitHub libraries, tokens and label pages
  Services/LinkService.cs           ← the lablink link to a desktop program
packages/                  lablink's .nupkg files (not on nuget.org; nuget.config points here)
tests/LabelForge.Core.Tests/       56 tests, run with `dotnet run`
tests/LabelForge.Render.Tests/     renders strips with the app's real SkiaSharp code to PNG (desktop)
tools/                     build, release and signing scripts behind the .cmd files; render_preview.py
.github/workflows/         Android release: builds and signs the APK for every release (or on demand)
```

## Before you build: check an unusual device first (10 minutes)

On ordinary Android phones and tablets this isn't needed. On a community Android port (such as GloDroid on a
PinePhone Pro), first confirm the two things this app depends on:

1. **Bluetooth LE reaches the printer.** Install Brady's own demo APK (sdk.bradyid.com → "Download a Demo App
   for the Brady Android SDK") and check that it finds and prints to the printer. If that fails, the problem is the
   OS's Bluetooth stack, not this app.
2. **Dock video and keyboard** (if docked). Plug in the USB-C dock and confirm HDMI output and a USB keyboard work.

## Build and install

Needs the .NET 10 SDK, the MAUI Android workload, a JDK 17 and the Android SDK (Visual Studio or VS Code with the
.NET MAUI extension installs these).

```bash
dotnet workload install maui-android
dotnet run --project tests/LabelForge.Core.Tests     # 56 core tests, no device needed
dotnet build src/LabelForge.App -f net10.0-android -c Release
adb install -r src/LabelForge.App/bin/Release/net10.0-android/android-arm64/org.labelforge.brady-Signed.apk
```

The first build downloads `BradyCorp.Maui.SDK` 3.4.2, SkiaSharp and QRCoder from NuGet.

### What has been verified

- **Core logic:** 56 tests pass (`tests/LabelForge.Core.Tests`); the release workflow runs them on every build.
- **Rendering:** `tests/LabelForge.Render.Tests` runs the app's real SkiaSharp renderer and checks that each strip is
  the exact pixel size for the printer's resolution and pure black and white. QR codes were decoded back to their data.
- **Builds:** every release is built by GitHub Actions with the full .NET 10 MAUI toolchain (MAUI 10.0.130,
  `BradyCorp.Maui.SDK` 3.4.2, `LabLink.Maui` 0.1.4) into a signed APK; v1.0.20 is the latest. Brady calls were checked
  against the package's own assemblies and XML docs.
- **Devices:** printing on the M211 from an Android phone; the app also runs on a 7" Android 14 tablet. The Windows
  variant (simulated printer) was last built on .NET 9.
- **Not yet tried on a device** (new in 1.0.20): the GitHub library setup (account token, linking, New token, the
  link check), the template and condition editors, and Save & publish.

Facts from Brady's package docs that the app relies on: `PrintAsync` sizes are in **inches**; `bitmapWidth` is the
size **across** the tape (at most the supply width); `SupplyWidth` is in **millimetres** (Brady's website says
inches, so the app accepts either); success is `PrintingStatus.PrintingSucceeded`.

## Test in the Android emulator (Windows)

Double-click **build-android.cmd**. It installs Java 17, the MAUI Android workload, the Android SDK and an
Android 15 x86_64 emulator (about 3–5 GB the first time), boots the emulator, then builds and installs LabelForge.
Re-run it after changes; later runs take a minute or two. Output goes to `build-android.log`. The emulator has no
Bluetooth, so printing needs the real phone; everything else can be tested.

## Test on a Windows PC first (no phone, no printer)

On Windows the project also builds a desktop version that uses a **simulated M511**, since Brady's SDK only runs
on Android and iOS. Everything except Bluetooth works: generated forms, live preview, templates, keyboard
shortcuts and the two-pane layout on a big screen.

```powershell
dotnet run --project src/LabelForge.App -f net10.0-windows10.0.19041.0
```

(or pick the "Windows Machine" target in Visual Studio and press F5). On the Printer tab: Find printer, Connect, and
choose the simulated tape width. Each "print" creates a folder under `Documents\LabelForge\sim-prints\`
containing the exact turned PNGs the M511 would receive and a `job.txt` listing the `PrintAsync` calls with their
arguments. The real Android adapter uses the same job-building code (`Services/PrintJobBuilder.cs`).

## First run

1. **Printer tab → Find printer → Connect.** The status line shows the loaded tape (e.g. "19.05 mm tape").
2. **Print calibration label.** It should read upright, with TOP EDGE at the top of the tape, and be 30 mm long.
   - LabelForge sends the label as you read it (Rotation 0°, the default since 1.0.9): Brady's SDK lays a
     picture's width along the tape and fits its height to the printable width, working out the length from the
     picture's shape. On the M211 the picture is cut to the 16 mm the printer can print, so nothing is rescaled.
   - Upside down: Rotation 180°. Sideways, squashed or tiny: try 90° or 270° (Compare shows Brady's preview of each).
   - Wrong length: try switching **Send explicit size** on (off by default since 1.0.9).
   - Measure the total tape that came out, subtract 30 mm, and enter the result as **Blank lead per print run** (about 9 mm on the M211: the printhead-to-cutter distance) so the
     estimates are accurate.
3. **Print tab:** pick a template, fill in the form, check the preview, press **Ctrl+P**.

### Keyboard shortcuts (docked)

`Ctrl+P` print · `F5`/`Ctrl+R` refresh preview · `Ctrl+S` save the current values as a new template
(in the editor: save) · `Ctrl+1/2/3/4` Print / Conditions / Templates / Printer tabs, `Ctrl+5` scan, `Ctrl+6` About (instant switching, no animation) · `Tab` moves through form fields in order.

On screens 900 px wide or more, the form and the preview sit side by side.

## Conditions (reusable, separate from templates)

Experimental conditions are the modules templates are built from: defined once on the **Conditions** tab (stored as `conditions/<id>.json`) and used by
any number of templates. The condition editor makes them as a form: name, set or single, values (with short forms) or **parts** (a module whose every value is a small record, e.g. a stain = target, dilution, host, colour; a section = position plus a list of stains), how a value prints on the label and in the QR code, starting values and limits. **Save** keeps it on this phone; **Save & publish** also sends it (and the modules it holds) to the linked modules library. Each condition shows up on the Print tab as **its own section**:

- **Set** (e.g. Treatment, Genotype, Timepoint): a list of values, one row per value with move ↑/↓ and a trash
  button, quick-add chips for the known values, and an Add box when typing is allowed. **Every value gets its own
  labels**, and sets multiply: 2 genotypes × 4 timepoints = 8 labels.
- **Single** (e.g. Stain, Tissue): one value for the whole batch, chosen from a dropdown (with "Other…" if custom
  values are allowed) or typed, with suggestion chips.
- **Input:** "dropdown" (pick from the list; optionally allow custom values) or "text" (type; the list becomes
  suggestions). Values can have a **short form** printed with `{key|short}` (Vehicle → Veh) to keep labels short.
- **Optional conditions** have a trash button on their section and come back with **Add condition**.

Built-ins: Antibody stain, Section, Staining panel, Cell line, Organoid type, Organoid age, Virus infection, Treatment (with its agents). More examples
(Treatment, Genotype, Timepoint, Sex, Stain, Tissue) are in `conditions/examples`, and two more templates
(standard slide, 1.5 ml tube) in `templates/examples`. Import them on the Templates tab ("Import file" or
"Paste JSON"); a condition file goes into the app's conditions folder. A template lists the conditions it uses:

```jsonc
"conditions": [
  { "ref": "genotype" },                                   // set → outer repeat axis
  { "ref": "timepoint" },                                  // set → next axis
  { "ref": "treatment", "optional": true, "enabled": false } // can be added in the form
]
```

### Multi-field conditions (stains, sections, panels)

A condition can have **fields**, so each value is a small record, and a field can hold a **list of another
condition's records**. The built-ins model stained organoid slides:

- **Antibody stain**: target protein, dilution, host species, colour. Prints as `SOX2-Red`; stains on one
  section are joined with `|`. The QR detail is `SOX2 1:500 Rabbit Red`.
- **Section**: position (Left/Middle/Right, each used once, printed `L`/`M`/`R`) plus 1–4 stains.
  Prints as `L: SOX2-Red|PAX6-Green`.
- **Staining panel**: an optional name plus 1–3 sections. It's a set: one panel when every slide is stained the
  same way, or several panels, each with its own slides.
- **Cell line**, **Organoid type** (short forms Ctx, Ret…) and **Organoid age** (D45…): one value per batch.

The **Organoid slide** template prints `#001 261213` / `H9 Ctx D45` / one line per section. Its "On the label"
card switches each line on or off, and its QR code (`"content": "all"`) holds every value of the slide, including
dilutions and hosts and any lines that are switched off. On 19 mm tape a QR code next to the text is at most about
12 mm, so full details make small cells; the preview warns when cells drop below 0.25 mm.

Template features this uses: `"forEach": "panel.sections"` repeats a line per item (item fields as `{position|short}`,
`{stains}`, plus `{i}`); `{panel.name}` reads a field; lines with `"toggle": true` get a switch;
`"qr": { "content": "all", "sizeMm": 12 }`.

## Label length, text and margins

The "On the label" card has **Maximum label length** (− / + in 1 mm steps, or type it). Labels stay as short as
their text needs, up to that length; longer text is set smaller. The value is remembered per template and is kept
by "Save as template". Under **Text & margins**: font (condensed, sans-serif, monospace, serif), largest and
smallest text size (text that doesn't fit shrinks down to the smallest, then warns), margin and line spacing.
"Use template defaults" undoes all of these, and **Save to template** writes them into the template file.

The template editor (Templates → Edit, or New template) builds a template without JSON, in four views of the same template:

- **Build:** its structure. *Modules*: the conditions it uses, in order (add from the Conditions tab's list; placeholder name; optional, and on at the start). *Fields*: its own inputs (key, type text/integer/choice/list/date/yes-no, label, help, required, limits, choices, format, starting value). *Labels per batch*: extra repeats (from a list field, given values or a number range), a running number, copies of each label. *Text lines*: the text with placeholders (insert them from a list of everything the template offers), size, alignment, bold, "only when" a yes/no field, "repeat for each" part of a multi-part module, and an on/off switch in the form. *QR code*: on/off and what it holds. Everything can be moved up/down or removed.
- **Layout:** tape width, length (shortest/longest, or fixed), font, largest/smallest text, margin, line spacing, date format and QR size.
- **All settings:** every setting in the file as a form made from the file itself: text, numbers and yes/no get inputs, groups open and close, lists of groups get items to add, move and remove, and any group can get a new setting. So a setting added in a newer version of the template format can be changed here too, without an app update. (The condition editor has the same under **All settings…**.) Settings this version doesn't know are kept when a template or condition is saved. Lists of plain values are typed one per line.
- **JSON:** the whole template (with a reference). In JSON the font is `"label": { "font": "condensed" }`.

**Check** shows what still needs fixing. **Save** keeps the template on this phone; **Save & publish** also sends it to the linked templates library and its modules to the modules library (with several linked libraries of a kind, LabelForge asks which).

Dates print with separators (`yy-MM-dd`, e.g. 26-12-14, by default); the QR code always uses `yyyy-MM-dd`.
The QR code sits exactly on the label margin, and the gap between it and the text equals the margin.

## Overrides on the Print screen

Templates hold the defaults. On the Print screen, **Label settings** (top card) overrides length, font, text sizes,
margin and line spacing for the whole label, and each condition card has **Text style on the label** (size %, bold,
font) for the line(s) showing that condition; if other conditions share that line, the card says so. Overrides are
remembered per template on that device; **Save to template** writes them into the template.

## Numbers with prefixes

Conditions and fields can be numbers (`"input": "number"` / `"type": "number"`) with a fixed prefix shown in front
of the box. Dilution is typed as 500 and prints as `1:500`; organoid age is typed as 45 and prints as `d45` on the
label and `day 45` in the QR code (`"prefix": "d", "detailPrefix": "day "`).

## Looking through the labels

Tap (or click) a label in the preview to open it full screen. Swipe left and right, use the ‹ › buttons or the
arrow keys to step through every label in the job; Esc closes. With the printer connected it opens on the Brady Printer
Preview; the button at the top switches to LabelForge's preview (see below).

## Dates, infections and treatments (organoid template)

- **Date collected** prints on the number line (the date that goes with the organoid's age). **Date sectioned** is always in the QR code; switch on its line ("Sect 26-12-01") under *On the label* to print it.
- **Virus infection** (virus, strain, MOI, time with a dpi/hpi picker, date of infection) and **Treatment** (one or more agents, each with a concentration and a unit picker, dates applied and withdrawn, time since withdrawal with a dw/hw picker) are optional sets. Switch them on with *Add condition*; each infection or treatment you add makes its own slides, just like panels. Example label line: `5BVdU 10µM+IFN-alpha 100U/mL 1dw`; the QR code spells it out (`1 days withdrawal`, `Date applied: 2026-11-28`).
- Number fields can have a unit picker (`"units": [{ "value": "hours post infection", "short": "hpi" }]`); the label shows the short form, the QR code the full one. Date fields (`"type": "date"`) store yyyy-MM-dd and print as yy-MM-dd unless the field sets `"format"`.

## QR code spacing and units

*Label settings → Text & margins → QR code* sets the QR size, the space between the QR code and the label edges, and the gap to the text (in the template: `qr.edgeMm`, `qr.gapMm`). Leaving the size empty makes the code as tall as the tape allows. The *mm / in* switch at the top of Label settings (and in the template editor) shows every length in millimetres or inches; templates always store millimetres.

In the preview, text that will be cut off is red with a red bar at the label's edge. Tap a label to see the missing part past the dashed cut line.

## Slides and tubes from labtrack

[labtrack](https://github.com/tshanebuckley/labtrack) keeps track of the organoids, plates and samples. Its **Labels** button (Staining, Fixed & samples) shows a QR code with everything about the slides or tubes you ticked:

1. In LabelForge, tap **Scan** and point the camera at the code. A long list comes as several codes: LabelForge says "1 of 2 read" and waits for the next, in any order.
2. **Scan as many as you like, one after another:** more codes from labtrack, and labels that are already stuck on (see below). A card above the camera counts them up — "6 slides to print". **Print these 6** opens them all as one print run.
3. The Print tab opens with one label for each, every one with its own code, conditions, stains and dates. A card at the top lists them; **Close this list** goes back to ordinary labels.
4. Choose the template if you want another layout. *Tracked slide* (slides, coverslips) and *Tracked tube* (tubes, blocks) are made for this, and LabelForge remembers which one you chose for each kind. What came from labtrack isn't asked for again; the rest (copies, conditions labtrack doesn't have) goes on every label.

### What the QR code holds

The tracked templates print **just the thing's code** (SL-A0004). That code is 7 characters, so it prints small and sharp even on the M211's
19 mm tape, and it never goes out of date: scanning it looks the thing up and shows what is recorded *now*.

Under *QR code → What the QR code holds* there are three others: **all the details** (nothing to look up, but 400–700 characters for a stained
slide, too dense for the M211 — the preview warns), **a link to a web page** (any phone camera opens it), and the template's own short text.

### Printing a label again, with what is recorded now

A slide gets its label before it is stained, so the label says nothing about the staining. Once the staining is recorded in labtrack:

1. **Scan** the label that is on the slide.
2. LabelForge looks the code up and adds the slide to the list, with its stains, dates and place as they are now.
3. Scan the next slide, and the next. **Print these 6** prints them all; stick the new label over the old one.

This needs the repository labtrack pushes to: *Templates → Shared library → Library settings → **4. Data repositories***, by name and (for a private
one) a token with *Contents: read*. LabelForge only reads them. A code that two computers both gave (from before they had letters) is shown with its
study, and you pick.

A saved run keeps its list, so labels can be printed again without labtrack.

**For your own templates:** `"items": [ "slide", "coverslip" ]` says what a template is for. Conditions fill in by their id; fields by these keys: `code`, `name`, `type`, `count`, `date_collected`, `date_fixed`, `date_made`, `date_sectioned`, `storage_unit`, `box`, `position`, `from`, and `details` for everything the template has no other place for. The codes are [labdomain](https://github.com/tshanebuckley/labdomain)'s, so any program that writes them can send labels here; its .NET library is in `packages/`, as LabLink is.

## Reading a label's QR code (Android)

Phone camera apps treat plain text in a QR code as a web search. Use the scan button at the right of the tab bar (Ctrl+5 with a keyboard) instead: it reads the code with the camera and lists every field by name (Cell line, Date sectioned, Treatment…), with one section or record per line. *Copy text* puts the raw text on the clipboard. The first time, Android asks for camera permission. Small codes: phone cameras can't focus closer than about 10 cm, so hold the label 15–20 cm away and use the **Zoom** slider until the code fills the frame (the zoom is remembered); LabelForge refocuses on the frame every few seconds, and tapping the picture focuses there. If it still won't read, **Take a photo instead** opens your phone's camera app (which switches to its close-up lens on its own) and reads the code from the photo.

## Releases: install LabelForge from GitHub on any Android device

No Google account or Play Store needed: the app is a signed APK attached to a GitHub release.

**One-time setup (PC)**

1. Put this folder in a GitHub repository (GitHub Desktop is the easiest way without a terminal). A public repository lets any phone download releases without signing in.
2. Double-click `build-android.cmd` once if you haven't (it installs Java), then `setup-signing.cmd`. It makes the signing key in `Documents\LabelForge-signing` (outside the repository) and opens a list of four secrets.
3. On github.com: repository → Settings → Secrets and variables → Actions → New repository secret. Add the four secrets exactly as listed, then delete `github-secrets.txt`.
4. **Back up `Documents\LabelForge-signing`.** Android only installs an update signed with the same key; if the key is lost, every phone has to uninstall LabelForge (losing its templates and settings) before installing a new build.

**Making a release:** github.com → Releases → Draft a new release → new tag such as `v1.0.0` on `main` → *Generate release notes* → Publish, or from a terminal:

```
gh release create v1.0.0 --repo <you>/<repo> --target main --title "LabelForge 1.0.0" --generate-notes
```

About 5 minutes later `LabelForge-1.0.0.apk` and `SHA256SUMS.txt` appear on the release (watch it on the Actions tab). *Actions → Android release → Run workflow* makes a test APK without a release. `build-release.cmd` builds the same signed APK on the PC instead, into `release\`.

**Installing on the phone:** open `github.com/<you>/<repo>/releases/latest` in the phone's browser, tap the `.apk`, and allow that browser to install unknown apps when Android asks. To get updates automatically, install **Obtainium** (from its GitHub releases or F-Droid) and add your repository's URL; it checks GitHub releases and installs new APKs.

The APK contains Brady's SDK; check Brady's SDK licence before making the repository or its releases public.

## Connecting the printer

Printer tab → **Find printer**. Printers appear as they're found (named after the model, e.g. M211-… or M511-…); tap **Connect** next to yours. Next time, **Reconnect to …** skips the search.

If it isn't found or won't connect:

- Turn the printer on; its Bluetooth light pulses when it's ready. Keep it within a few metres.
- **M211 (and M610): one phone or app at a time.** The first phone or app that connects "owns" the printer and every other one is refused, even after it disconnects. To release it: close Brady Express Labels, hold the printer's **power button for 5 seconds** until the Bluetooth light pulses, then tap Connect in LabelForge straight away.
- M511: if Brady's Express Labels app is open on screen on any phone, switch away from it.
- Turn on Bluetooth **and** Location, and allow "Nearby devices" and "Location" when LabelForge asks.
- Don't pair the printer in Android's Bluetooth settings (Brady advises against it); if it's listed there, Forget it.
- Still stuck: Printer tab → **Connection log** → *Copy log*, and send it along with what you tried.

**Prints come out black, blank, small or garbled (Brady Printer Preview).** Brady's printer software sizes and turns LabelForge's picture of each label by its own rules. A print that is only a small black block usually means the picture was turned the wrong way and shrunk to fit. Printer tab → *Brady Printer Preview* → **Compare with the printer's preview** shows Brady's own preview of the calibration label for each way of turning it (0°, 180°, 90°, 270°), without using tape: tap **Use this** under the one that reads TOP EDGE along the label, then print the calibration label. If the print still differs from the preview, try switching *Send explicit size* off. If every preview is black, try another *image coding* (pure black and white, black on transparent).

**Labels print as one solid black block.** Solved in 1.0.10: on the M211, Brady's SDK printed a PNG without an alpha channel as one solid block, whatever it showed. LabelForge now sends PNGs with an explicit, fully opaque alpha channel (Printer tab → *Image file format* 2, the default).

**M211 limits.** It prints at 203 dpi and covers only the middle 16 mm (0.63 in, Brady's SDK limit) of 19 mm tape. LabelForge reads the tape width from the printer (templates use it by default) and, when the printer reports its offset to the printable area, works out the printable width from that (never more than the model's limit); the Printer tab shows the result and where it came from, and the connection log lists the raw values. LabelForge keeps text and QR codes inside that band and sizes QR cells in whole printer dots; an all-details QR code is too dense for it (the preview warns), so use a QR link (below) or the short QR text.

## QR codes on small labels

The organoid template adds a QR code with every detail by default (switch it off under *On the label*). To keep it scannable and leave room for text:

- **Automatic size:** the code is just big enough for cells of 0.34 mm (4 printer dots), up to the tape height. Set a fixed size under *Text & margins → QR code* if you prefer.
- **Where it goes:** *Beside the text; on its own piece if the text won't fit* (the default), *Always beside the text*, or *Always on its own piece*. On its own piece, the QR code prints first, followed by a dashed cut line: cut there and stick the QR code on the other side of the slide. The text then gets the whole label length.
- **Smaller content:** set-up values (slides per panel, first number, replicate) are left out, and infections and treatments are written compactly ("Zika virus; MOI 0.1; 3 days post infection; infected 2026-11-27"). If a code still gets too dense to scan (cells under 3 printer dots), the preview warns you.
- **Colours** print as short codes (R, G, B, FR, M, C, Y, W, DAB); the QR code keeps the full names.

## QR codes that link to a web page

Instead of all the details, a QR code can hold a short link: *Print → Text & margins → QR code → What the QR code holds → A link to a web page with all the details* (or set it in the template). When you print, LabelForge saves one page per label in the label store (one commit per print run), in a folder for the day and numbered in print order: `l/2026-12-14/007_k3q9x2ma.md` (the 8 random characters keep names unique when two phones print on the same day), then prints the labels with each page's address. Any phone camera opens the page in the browser; LabelForge's own scanner shows the details without leaving the app.

- **Needs** a label store: a GitHub library that holds label pages, linked in Library settings (see *Shared library* below) and chosen under **Label pages go to** next to this setting. If saving fails, LabelForge offers to print with all the details in the code instead.
- **Public:** anyone with a label's link can read its page, and anyone can browse a public repository. Keep confidential information off the labels, or use a private repository (then only people with GitHub access to it can open the pages).
- **Smaller code:** github.com addresses work with no set-up. For shorter addresses (a smaller code, more room for text), switch on GitHub Pages for the label store (Settings → Pages → Deploy from a branch → main, / (root)) and tick *Shorter links with GitHub Pages* in Library settings. On the M211 (19 mm tape), the organoid label's link QR code usually goes on its own piece to cut off; the preview shows which.

## Brady Printer Preview on the Print screen

Tap a label in the Print screen's preview to look through the labels one at a time. With the printer connected, the viewer opens on the **Brady Printer Preview**: Brady's own preview of the whole print job, shown label by label at the same scale as LabelForge's view, so swiping or the arrows walk along Brady's preview. The button at the top switches to **LabelForge's preview** (cut-off text in red) and back. Without a printer, the viewer shows LabelForge's preview.

## Handheld barcode scanner

A 2D barcode scanner in keyboard mode (Bluetooth HID, or its USB / 2.4G receiver through a USB-C adapter) reads QR codes in place of the camera: with **Scan** open, pull the trigger and the code shows as if the camera had read it, a desktop's lablink code included. LabelForge gathers what the scanner types until it pauses for a quarter of a second, so codes over several lines arrive whole. Nothing is taken while a text box has focus, and only on the Scan screen. Label QR codes holding a link are plain text and always come through; for codes holding all details, the scanner must type characters like µ and ° on Android (check its output or Unicode setting).

## Sending label details to a desktop program (lablink)

LabelForge speaks [lablink](https://github.com/tshanebuckley/lablink): a short-lived, encrypted Bluetooth link from the phone to a desktop program, opened by a QR code, so what's on a slide's label can be stored with the images taken of it.

1. The desktop program shows a lablink QR code.
2. In LabelForge, tap **Scan** and scan that code. LabelForge asks for the *Nearby devices* permission the first time, then waits for the program to connect (a card above the camera says so). Keep the scan screen open.
3. When the card says **Linked to …**, scan a label's QR code (all details or a link to its page). Its details show with **Send to …** on top; **Show the message (YAML)** shows exactly what will be sent.
4. The program answers *accepted* or *not accepted*, with a note (e.g. which image it was stored with). **Scan the next label** carries on; **Unlink** ends the link.

**When the connection happens.** The link is made once, right after the desktop's code is scanned, and is reused for every label: the phone advertises over Bluetooth, the desktop finds it and connects, and both check the code (the card turns to **Linked to …**). Scanning a slide's label doesn't connect anything; it only sends over the link that is already open. The card shows how long it has been waiting or linked and which Bluetooth devices are connected. The link stays open until **Unlink**, the desktop code expires, 32 labels are sent, or a minute passes with no messages (lablink's idle rule; scan the desktop's code again after that). While the camera still sees the desktop's code, rescanning it is ignored, so it can't restart the link.

**Log.** Every step is logged with times: the code read, permission, Bluetooth state, advertising, Bluetooth connections, the handshake, each message, the answer and the round trip, and why the link closed. Lines that start with `lablink:` come from lablink itself (0.1.4): each Bluetooth device that connects, subscribes or writes, and which one proved it holds the code's key. Open it from **Log** on the link card or **About → Desktop link → Open the lablink log**, then **Copy** or **Share** it. It is kept in `lablink-log.txt` in the app's data folder (last 600 lines), and also goes to the Android log under `LabelForge.lablink` (`adb logcat -s LabelForge.lablink`).

The message is YAML: the label's template (`labelforge_template`) and every detail on the label, each with a comment saying what it means (its name on the label, what it is, units, "a date" …), taken from the template and the condition library. Numbers and yes/no become numbers and true/false; the rest is text. LabelForge sends the kind `labelforge.label` if the program accepts it, otherwise the program's metadata kind. A link ends when either side is done, after a minute without messages, or when the desktop code expires (5 minutes unless the program sets otherwise); a link carries at most 32 labels.

LabelForge uses lablink's own packages: `LabLink.Maui` (the phone's Bluetooth side, built for .NET 10, which is why LabelForge targets `net10.0-android`) and the `LabLink` core it brings along. They aren't on nuget.org, so the two `.nupkg` files from a lablink release sit in `packages/` and `nuget.config` points there. To update lablink, replace both files and change the `LabLink.Maui` version in `LabelForge.App.csproj`.

## About tab

The ⓘ tab (Ctrl+6) shows the app version, the device, how many labels this phone printed today and in total, the next label page number for QR links today (from the shared library, across all phones), the printer and the library settings.

## Tape left

When the printer is connected, the Printer tab shows a bar of tape left next to the printer's battery (battery icon), and the Print screen's footer line sums them up (e.g. "● M211 · 19.05 mm · tape 62% · battery 100%"); the Print button is greyed out while no printer is connected. Tap the bar or the battery for the full report: tape left, how many more runs or labels it's enough for, the cartridge, the roll length and the printer's battery.

- The printer reports a whole **percentage**, and only Brady's smart cartridges report it at all. To turn that into metres, LabelForge needs the roll's length: type it in on the report (it's on the cartridge box), or let LabelForge **learn** it. LabelForge knows exactly how much tape each print uses, so once the percentage has fallen 3 points it knows the roll length. It remembers this per cartridge type.
- **Before every print** the job is checked against what's left. A job that can't fit isn't started; LabelForge offers to print the labels that do fit, so you can finish after loading a new cartridge. A job that might run out near the end asks you to confirm. Without a known roll length, only an empty or unrecognised cartridge blocks printing, and below 5% you're warned.

## Saved runs

**Saved runs** at the top of the Print screen (Ctrl+O):

- **Save** keeps everything on the Print screen: the template, every value and record (sections, stains, infections, treatments), the on/off switches and the label settings. *Update this run* overwrites the run you opened; *Save as new* keeps both.
- **Open** puts a run back on the Print screen, to print the same labels again or as the starting point for the next staining. A run carries a copy of its template and conditions.
- **Delete** removes it from this phone.

Runs are kept on this phone only (no Google Drive or other file copies).

## Shared library (GitHub)

LabelForge keeps its shared work in GitHub repositories, called libraries. Each library holds **one** kind, never mixed:

- **Templates:** label layouts (`templates/*.json`).
- **Modules:** the pieces templates are built from, the conditions (`conditions/*.json`).
- **Label store:** the pages label QR codes link to (`l/`, a folder for each day).

A file at the repository's root, `.labelforge`, marks it and says which:

```json
{ "labelforge": 1, "holds": "templates" }
```

(`"conditions"` or `"modules"` for a modules library, `"labels"` for a label store.)

The setup is in Templates tab → *Shared library* → *Library settings*, in three steps. LabelForge has no OAuth app or client ID: each token is one you make and approve on github.com, from a form LabelForge fills in.

1. **Connect to GitHub** (one account token). Under *Repository access* choose **All repositories**; the permissions are *Metadata: read* and *Repository creation: read and write* (if Repository creation isn't ticked, *Add permissions* → search for it). It lists your libraries and makes new ones; it can't read or change any files.
2. **Your libraries.** The libraries this phone knows, each with what it holds. The list is kept on the phone and only asked of GitHub when you connect, once the first time, and when you tap **Refresh the list from GitHub**. It covers every repository the account token can see; without it, the public repositories of a library's owner. A repository counts as a library when its `.labelforge` file says so; LabelForge can read that file in public repositories and linked ones (the account token sees no files). Where it can't, a description starting "LabelForge library" (libraries made in LabelForge) or "labelforge" in the name counts, as *not marked yet*.
   - **Link** gives LabelForge a token for that one library: *Only select repositories* → that repository, *Contents: read and write*. For a repository without a `.labelforge`, you choose what it holds and linking writes the file. Linked libraries can be published to or get label pages; others can still be browsed and imported if public. Linking checks the token can save there before keeping it: by writing the `.labelforge`, or, when the library already has one, by a dry run (the file put back with its own contents but an old version, which GitHub turns down without saving), so a read-only token or one made for another library is refused. New token does the same before replacing a token.
   - **Use for templates / Use for modules** chooses which templates or modules library the Templates and Conditions tabs browse and publish to.
   - **What it holds** (linked libraries) rewrites the file; **Unlink** forgets the library's token.
   - **New token** (linked libraries) makes a replacement for a token that expired, was revoked or is running out. The old token stays in use until the new one checks out; then revoke the old one on GitHub (*Manage tokens*). Each linked library shows when its token expires (in red from 30 days before). Tokens last a year; the account token has its own **New token** under step 1.
3. **Add a library.** With the account connected, give a name (public or private), choose what it holds and tap **Make it on GitHub**: GitHub makes it with a README and LabelForge's description, and the link panel opens for it (linking writes its `.labelforge`). Or add an existing repository by owner/name or its address (e.g. one shared with you).

**The label store** is chosen with the QR code: Print → *On the label* → QR code → *A link to a web page* → **Label pages go to** (label stores only). Labels printed with an earlier store still open from the scanner: LabelForge reads a scanned link from whichever known library it belongs to.

- **Browse and import:** Templates or Conditions tab → *Shared library* (the templates or modules library in use). No account needed for a public library. Importing a template also imports the modules it needs from the modules library.
- **Publish:** the cloud-upload icon on a template or condition (needs that library linked). Publishing a template also publishes the modules it uses, to the modules library; unchanged files are skipped.

Tokens are kept in the phone's secure storage and removed from the clipboard after pasting; revoke them on GitHub any time (*Manage tokens on GitHub*). A connection made with an earlier version (one token, one library for everything) carries on: that library stays in use for all three until you mark it and choose others. If a library belongs to a GitHub organization, its owners may have to approve the token first. Lab mates without write access can still import; to contribute they can send you the file (share icon), or you can add them as collaborators.

## UI conventions

The interface follows Material Design 3 and WCAG 2.2 AA: 48×48 touch targets, a visible label on every input,
errors shown in words next to the control they belong to (plus a summary in the preview), icon-only buttons with
spoken descriptions and tooltips, light and dark themes with sufficient contrast, and one primary action per
screen ("Print N labels" in the bottom bar). On narrow screens (a phone held upright) the tabs show icons only,
the top bar stacks, and multi-field forms drop to one column.

## Templates (schemas)

Saved as one JSON file per template in the app's data folder. On the Templates tab you can make and edit them in the
template editor (see *Label length, text and margins*; its JSON view has a reference and validation), duplicate, copy JSON to the clipboard, share the file, import from a file
or the clipboard, and restore the built-ins. **Save as template** on the Print tab keeps the layout and stores
what you typed as the new defaults, e.g. "Tubes – mutant screen".

```jsonc
{
  "schemaVersion": 1,
  "id": "tube-1-5ml",
  "name": "1.5 ml tube (side)",
  "label": { "tapeWidthMm": 12.7, "lengthMode": "auto", "minLengthMm": 8, "maxLengthMm": 28,
             "maxFontMm": 3.0, "condensed": true, "cutGuides": "line", "cutBetween": "cond" },
  "fields": [
    { "key": "conditions", "type": "list", "label": "Conditions (one per line)", "default": ["WT", "KO"], "required": true },
    { "key": "timepoints", "type": "list", "default": ["0h", "2h", "6h", "24h"] },
    { "key": "reps",  "type": "integer", "default": 1, "min": 1, "max": 20 },
    { "key": "start", "type": "integer", "default": 1, "format": "000" },
    { "key": "qr",    "type": "bool", "label": "Add QR code" }
  ],
  "repeat": {
    "axes": [ { "name": "cond", "field": "conditions" },      // outermost
              { "name": "tp",   "field": "timepoints" },
              { "name": "rep",  "from": 1, "to": "reps" } ],  // changes fastest
    "counter": { "name": "n", "start": "start" }
  },
  "lines": [ { "text": "S{n}", "size": 1.3, "bold": true },
             { "text": "{cond} {tp}" },
             { "text": "{date:yyMMdd} r{rep}", "size": 0.8 } ],
  "qr": { "text": "S{n}|{cond}|{tp}|{rep}", "showIf": "qr" }
}
```

- **Field types:** `text`, `integer`, `choice` (with `options`), `list` (one entry per line), `date` (`"today"`), `bool`.
- **Repeat:** the labels are every combination of the axes. An axis takes its values from a list field, a
  `values` array, or a `from`/`to` range (numbers or integer-field names). `counter` gives a running number;
  `copiesEach` repeats each label.
- **Placeholders:** `{field}`, `{axis}`, `{n}`, plus `{index}` `{total}` `{copy}` `{today}`; formats like
  `{n:000}` and `{date:yyMMdd}`; filters `{cond|upper}`.
- **Lines** share the tape width by `size`. `align` sets left, center or right; `showIf` names a bool field.

Built-ins: **Organoid slide** (see *Multi-field conditions* above), **Tracked slide** and **Tracked tube** (see *Slides and tubes from labtrack*) and **Calibration**. In `templates/examples` to
import: **Microscope slide** (3/4 in tape, max 24 mm, so it fits across the frosted end) and **1.5 ml tube** (1/2 in
tape, max 28 mm around a ~34 mm circumference, optional QR, one strip per condition).

## Notes

- On a PinePhone Pro (discontinued by Pine64), keep a GloDroid image backed up.
- Die-cut labels have their own fixed length. If die-cut stock is loaded, the app warns you.
- Printing is pure black on white with no anti-aliasing, and QR modules are snapped to whole printer dots
  (300 dpi on the M511, 203 dpi on the M211) so codes scan reliably.
- **To check later (lablink, low concern):** lablink's .NET package uses YamlDotNet 16.3.0, which has a high-severity
  bug ([GHSA-r5w3-c3gf-w53h](https://github.com/advisories/GHSA-r5w3-c3gf-w53h): a crafted YAML document crashes
  whatever *reads* it, fixed in 18.1.2). LabelForge only sends messages and never parses YAML, so it isn't exposed;
  a .NET program receiving through lablink would be. Fix it in lablink (`bindings/dotnet/LabLink/LabLink.csproj`,
  YamlDotNet 18.1.2, then run its tests: a major-version update), then move LabelForge to the new lablink version.
  The build's NU1903 warning goes away with it.
