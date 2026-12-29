---
description: Ensure all generated Smart DE icons use transparent backgrounds with no opaque card/squircle backdrop
---

# Transparent Icon Standard

- Every icon generated for Smart DE (whether raster PNG, multi-resolution ICO, WPF `DrawingImage` in `Services/ColorfulIconHelper.cs`, or inline XAML `<Path>`) MUST have a **100% transparent background**.
- Do NOT draw opaque squircle cards, dark rounded-square backdrops, solid white/colored tiles, or outer box rims behind icons.
- Center the icon glyph cleanly inside a transparent canvas (`Color.Transparent` / `Brushes.Transparent`) with generous fill (~80–90% of canvas bounds) so it remains crisp at small UI sizes (`12–16px`) and header sizes (`22–34px`).
- If an AI-generated raster icon arrives with a solid or card background, strip the outer background and rim with smooth anti-aliased edge alpha before saving PNG/ICO assets, and visually verify the result on a checkerboard preview.
- Keep contrast legible on both dark and light themes: use saturated Ember foreground strokes/shapes (`#FFAD75`, `#88DDC1`, `#9EC8E1`, `#CAB7F4`, `#E3C980`, `#FF938F`, `#FAF7EF` with subtle dark stroke outlines or translucent fills where needed).
