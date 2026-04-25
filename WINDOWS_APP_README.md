# DisplayColorProbe

这是一个 Windows 原生小程序，用来把测试链路收敛到：

- 应用自己通过 Windows `MSCMS/WCS` 把源 ICC 颜色严格转换到当前显示器 ICC
- 应用自己画“宽色域源图”和 `sRGB` 参考图
- 直接读取当前窗口所在显示链路的 ICC profile 路径

目的：

- 不再依赖浏览器
- 不再依赖 `WinForms`
- 不再依赖第三方图片查看器
- 只看一件事：显示器切到 `sRGB` 模式后，宽色域源图是否更接近 sRGB 参考图

## 文件

- `Makefile`
- `DisplayColorProbe.csproj`
- `Program.cs`

## 严格版现在怎么工作

- 程序不再直接依赖手写近似 `RGB` 数值。
- 每个测试色块都按 `源 ICC -> 当前显示器 ICC -> 设备 RGB` 实时转换。
- `1` 显示宽色域源图：背景来自宽色域源空间端点色，形状来自对应的 `sRGB` 端点色。
- `2` 显示 `sRGB` 参考图：背景和形状都来自 `sRGB` 端点色，所以理论上应趋近平图。
- 底层位图传给 `MSCMS` 时按 `BGR` 三元组顺序编码，避免 Win32 `BM_BGRTRIPLETS` 下把通道顺序传反。
- 如果系统没有返回当前显示器 ICC，程序会按标准 `sRGB` 显示链路解释，这和 Windows 文档里的 “no profile => interpret as sRGB” 约定一致。
- 界面会额外显示三块诊断信息：源空间、显示链路、变换状态，方便确认当前到底用了哪个 profile 和是否走了 `sRGB` 回退。
- 程序会每 0.5 秒自动轮询一次显示 profile，不再需要手动刷新。
- 程序已启用 `Per-Monitor DPI Aware V2`，并按窗口尺寸和 DPI 自适应缩放布局与字体。

## 源 profile

- 默认优先使用 `Display-P3`。
- 程序会优先在可执行文件目录查找，再查：

```text
C:\Windows\System32\spool\drivers\color\
```

- `Display-P3` 可识别文件名：

```text
DisplayP3.icc
DisplayP3.icm
Display P3.icc
Display P3.icm
DCI-P3.icc
DCI-P3.icm
```

仓库不跟踪 `DisplayP3.icc`。
如果你把本地 `DisplayP3.icc` 放在项目目录，`build/publish` 时会自动复制到输出目录。
如果找不到 `Display-P3` 对应 ICC，程序会明确显示“严格版不可用”的状态，而不会再假装结果仍然可信。

## 在 Windows 上编译

前提：

- 安装 .NET 8 SDK

如果你在类 Unix 环境里构建，也可以直接用：

```bash
make build
make publish
```

在本目录执行：

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

输出目录通常在：

```text
bin\Release\net8.0-windows\win-x64\publish\
```

如果你不需要单文件，也可以：

```powershell
dotnet build -c Release
```

## 仓库内容

- 仓库现在只保留这个 Windows 程序本体及说明，不再包含旧的网页验证页、脚本和生成图片。
- 本地放置的 `DisplayP3.icc` 不纳入 Git；程序仍支持从项目目录、输出目录或系统 color 目录加载同名文件。

## 使用

启动后：

- `1` 显示宽色域源图
- `2` 显示 sRGB 参考图
- `Space` 在两张图之间切换
- `F` 或 `F11` 切换全屏
- `Esc` 退出全屏

## 诊断怎么看

- `源`：固定使用 `Display-P3`，并显示实际命中的源 ICC 路径。
- `链路`：同时显示“显示设置 / WCS 设备名 / DC”三条读取结果，便于判断是哪条链路在变化。
- `状态`：当前 rendering intent 和整条严格变换链路是否建立成功。

## 判读

1. 先显示“宽色域源图”，让显示器处于原生 / 广色域模式。
2. 看中间形状是否可见。
3. 切到显示器 `sRGB` 模式。
4. 再看“宽色域源图”和“sRGB 参考图”是否趋近。

如果切到显示器 `sRGB` 模式后，宽色域源图明显更接近 sRGB 参考图，更像“正确缩限”。

如果切到显示器 `sRGB` 模式后，宽色域源图仍然明显保留那些形状，更像没有把宽色域差异正确收回。

## 限制

- 这里不再依赖浏览器或图片查看器，但最终仍然依赖 Windows 返回的当前显示器 ICC 是否和显示器 OSD 模式同步。
- 严格版对“色块颜色”已经是 profile-based transform；不过测试图仍然是程序自己生成的几组平面色块，不是通用图片查看器。
- 如果你的显示器切到 `sRGB` 模式时，Windows 仍然暴露旧的显示器 ICC，那么程序只能按那个旧 ICC 继续转换，结果仍会被这类系统状态不一致影响。
