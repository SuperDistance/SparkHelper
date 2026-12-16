# SparkHelper brand

**Mark:** a four-point spark at the centre of a tuning dial (270° arc open at the bottom, ~76 % "level", bright tip).
Spark = RTX Spark / energy; dial = tuning. Drawn from one geometry in `src/SparkHelper.App/Branding.cs`.

| File | Use |
|---|---|
| `logo.svg` | README, website, docs (vector) |
| `logo-512.png` | stores, package managers, places without SVG |
| `app.ico` | exe / window / taskbar icon (16–256 px; below 24 px the dial is dropped for legibility) |
| `social-preview.png` | GitHub › Settings › Social preview (1280×640) |
| `tray-preview.png` | review sheet: tray glyphs per profile and size on dark/light taskbars |

**Palette**

| Name | Hex | Use |
|---|---|---|
| Mint | `#3FE0A8` | brand accent, Efficient profile |
| Mint light | `#9CF7C6` | gradients, highlights |
| Teal | `#14A99A` | gradients |
| Ember | `#FF6B4A` | Performance profile |
| Sky | `#5AA9FF` | Battery Saver profile |
| Slate | `#A0A4AA` | Windows defaults / custom profiles |
| Tile | `#232830` → `#0E1013` | icon background |

The palette is intentionally distinct from NVIDIA's brand green; SparkHelper is not affiliated with NVIDIA.

**Tray icon:** the spark glyph alone (no tile, the taskbar is the background) in the active profile's colour, with a
thin dark rim so it reads on light and dark taskbars, rendered at the exact small-icon size for the current DPI.

**GitHub button:** the dashboard's link to the project page draws GitHub's mark (the Invertocat, from GitHub's Octicons, MIT) in the text colour.
It is GitHub's logo, used unmodified and only to link to the repository on GitHub, as [GitHub's logo guidelines](https://github.com/logos) allow;
it is not part of SparkHelper's brand.

Regenerate all PNG/ICO assets after changing `Branding.cs`:

```
SparkHelper.exe --export-brand assets/brand
```
