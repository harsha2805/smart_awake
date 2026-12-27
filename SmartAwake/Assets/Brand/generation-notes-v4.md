# Transparent power-clock icon

Edited from `smart-awake-logo-v3.png` using the built-in OpenAI image_gen tool.
The generated RGBA source is `smart-awake-logo-v4.png`; its background and empty
interior have genuine alpha transparency. The copper emblem is the only artwork.

`./export-icons.ps1 -Version v4` preserves alpha when resizing into
`smart-awake-tray-v4-32.png` and `smart-awake-v4.ico` (nine sizes, 16–256px).
The executable, WPF window, tray, and installer reference v4. Installed shortcuts
explicitly reference the versioned ICO to avoid reusing the executable's cached
shortcut icon. An already running executable must be updated and restarted to
display the new resources; source builds do not update installed copies.

## Exact editing prompt

Use case: background-extraction. Edit the supplied Smart Awake icon. Remove the entire charcoal background, including the interior empty space within the power ring and all surrounding space. Output a genuinely transparent RGBA PNG with alpha zero in empty space, not a checkerboard painted into the image. Keep ONLY the copper power-button plus clock emblem; preserve its exact silhouette, clock hands, copper color, bevels, highlights, proportions and centered square composition. Clean antialiased edges, no dark halo, no backdrop, no added shadow, no enclosing tile, no text. Preserve the existing design; change only the background to transparency.
