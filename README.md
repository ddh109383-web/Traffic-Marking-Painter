# Traffic Marking Painter

[![Paradox Mods](https://img.shields.io/badge/Paradox%20Mods-171971-blue)](https://mods.paradoxplaza.com/mods/171971/Windows)
[![Paradox Forum](https://img.shields.io/badge/Paradox%20Forum-Feedback%20%26%20Bugs-orange)](https://forum.paradoxplaza.com/forum/threads/traffic-marking-painter-support-bug-reports-feedback.1955202/)

A standalone, **100% cosmetic** road, junction, and roundabout marking studio for **Cities: Skylines II** — zero Harmony patches, zero traffic AI changes, and zero save-file pollution.

## Features

- **Full Road & Junction Coverage**
  Supports standard intersections, vanilla roundabouts, multi-node custom roundabouts, width-transition / Node Controller stretched nodes, regular road segments, and multi-segment curved viaducts.
- **C¹ Smooth Curves & Pen-Tool Sculpting**
  Automatically snaps to vanilla lane dividers and carriageway edges. Supports continuous click-and-follow painting across multiple viaduct segments, independent endpoint detachment & dragging, lateral offsets, tapered start/end lane widths, and 0.2%-precision trim ranges.
- **CAD Trim / Break & Intersection Restyling**
  Precision CAD Trim cleanly cuts overhanging lines at any visible intersection, supports drag-sweep fence trimming and free breaking without damaging filled gore islands, and allows restyling any sub-segment between two intersections.
- **Curved Gore & Free Polygon Fills**
  Uses planar half-edge topology (DCEL) to auto-detect minimal enclosed curved faces, plus a free polygon mode to patch any gap. Supports diagonal hatch, V-chevron hatch, solid fill, and no-stopping box grids with 1° angle tuning and viaduct height offset.
- **Japanese-Style & Full Road Marking Library**
  Includes Japanese-style dual-edge color blocks, terracotta `>` chevron lanes, full-lane color bands, curved hatched shoulders, speed-reduction fishbone teeth, rumble strips, shark-teeth yield triangles, crosswalks, bike crossings, 3D low curbs, CS2-style curved road arrows, and TrueType vector road text.
- **12 Built-in Game Languages**
  Automatically follows your active game language (`en-US`, `zh-HANS`, `zh-HANT`, `ja-JP`, `ko-KR`, `de-DE`, `fr-FR`, `es-ES`, `it-IT`, `pt-BR`, `pl-PL`, `ru-RU`), with template export and custom override support in `ModsSettings/JunctionMarkings/lang/`.
- **Zero-Pollution External Storage & Vanilla Recovery**
  Markings are saved externally to `ModsData/JunctionMarkings/Saves/<CityId>/<SaveId>.json`, with per-junction JSON import/export, automatic restoration of hidden vanilla markings before saving, and 1-click citywide recovery.

---

**中文简介**：独立 *Cities: Skylines II* 纯外观路口、环岛与道路精细画线模组，支持日式与常规全套标线、CAD 剪切、弧边导流岛填充、原版风格箭头与路面文字。零 Harmony 补丁，不修改行车寻路与车道路权，外置 JSON 存档绝不污染原版存档，内置全部 12 种游戏语言。
