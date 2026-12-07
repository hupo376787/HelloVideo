# HelloVideo B6 图标

采用用户选定的 B6 Luminous H 方案。使用内置 imagegen 工具生成，未使用 CLI/API 回退。

- PNG 是 1024×1024 RGBA 主资源。
- ICO 包含 16、24、32、48、64、128、256 像素版本。
- ICNS 用于 macOS 应用包。
- SVG 只是内嵌同一 PNG 的兼容封装，不是纯矢量源稿。
- 首页 BrandMark、标题栏和窗口图标复用同一 PNG；可执行文件和文件关联使用 ICO。
- 格式转换只进行缩放和编码，保留生成图像的 alpha 通道。

## 生成提示词

Use case: logo-brand / precise-object-edit. Input image 1 is the previously approved concept comparison board. Extract and faithfully recreate ONLY the bottom-right icon labeled 'B6 LUMINOUS H' as ONE standalone high-resolution production desktop application icon for HelloVideo. This is an identity-preserving refinement, not a new concept. Keep B6's exact overall silhouette, proportions and colors: white to very pale lavender porcelain rounded-square app tile; thick upright lavender left pillar and cyan-blue right pillar, broad silky lavender-purple folded ribbon bridging the H diagonally, cool blue highlights and deeper violet underside; a crisp white rounded right-facing play triangle flush in the middle of that ribbon. Keep the beautiful smooth softly dimensional satin/glass material and gentle luminous cool gradients. The form must read as a folded H, as in B6. Composition: square canvas, strictly front-facing, tile centered with consistent small safe padding all around (tile about 90 percent of canvas width and height); whole tile and all curved corners fully visible, no clipping. Tile surface is opaque pale porcelain, outside the rounded tile is genuinely transparent alpha, no rectangular white backdrop. Keep external shadow exceptionally subtle and contained within safe padding. App icon only: remove ALL board layout, other icons, all titles and labels; no 'HelloVideo' text, no B6 label, no watermark, no sparkle, no extra decoration. Preserve B6 chosen identity, do not change to B1-B5. Crisp polished high-resolution edges suitable for making Windows ICO, macOS ICNS and Linux PNG.

## 边缘整理提示词

Preserve the exact H ribbon geometry, white play triangle, cyan-lavender-blue colors and opaque pale porcelain rounded-square tile. Remove exterior drop shadow, grain, flecks, haze, blue glow and fuzzy pixels around the tile. Outside the tile is transparent with a smooth antialiased edge. Keep all dimensional lighting inside the tile. No text or new shapes.

