# 图片版色域缩限测试

生成文件：

- `adobergb_endpoint_sheet.png`
- `srgb_flat_reference.png`

这次只看一件事：`形状是否消失`。

思路：

- `adobergb_endpoint_sheet.png` 是带 `AdobeRGB1998 ICC` 的宽色域测试图。
- 每个大色块背景都用 `AdobeRGB` 的端点色直接编码。
- 中间形状不是随便换颜色，而是把对应的 `sRGB` 端点色转换到 `AdobeRGB` 空间后的等价编码。
- 所以在支持 ICC 的查看器里，广色域显示模式下，这张图通常应能看出中间形状。

- `srgb_flat_reference.png` 不是另一套主观参考图。
- 它是把上面的宽色域测试图，严格做一次 `AdobeRGB -> sRGB` 颜色转换后得到的结果。
- 这张图代表“如果宽色域差异被完整收回到 sRGB，理想上应接近什么样”。

怎么用：

1. 用支持 ICC 的图片查看器打开两张图。
2. 先让显示器处于原生 / 广色域模式。
3. 看 `adobergb_endpoint_sheet.png`，此时中间形状通常应可见。
4. 再切到显示器 `sRGB` 模式。
5. 重新看 `adobergb_endpoint_sheet.png`，并和 `srgb_flat_reference.png` 对照。

怎么判读：

- 如果广色域模式下 `adobergb_endpoint_sheet.png` 能看出形状，而切到显示器 `sRGB` 模式后它变得接近 `srgb_flat_reference.png`，这更像“宽色域差异被正确收回”。
- 如果切到显示器 `sRGB` 模式后，`adobergb_endpoint_sheet.png` 仍明显比 `srgb_flat_reference.png` 更能看出形状，那更像没有正确收回。

要注意：

- 这已经脱离浏览器，但仍依赖图片查看器是否尊重 ICC profile。
- 这里用的是 `AdobeRGB`，不是严格的 `Display-P3`。原因是当前环境没有现成的 `Display-P3 ICC`。不过用于测试“宽色域内容切到显示器 sRGB 模式后是否应趋近平图”这个目的，逻辑是成立的。
- 如果你的显示器切到 `sRGB` 模式时，Windows 里的显示器 profile 没同步变化，任何色彩管理查看器都可能被这个不一致状态影响，所以这仍然不是绝对证明，只是比浏览器链路更干净。
