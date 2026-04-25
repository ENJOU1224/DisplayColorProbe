# DisplayColorProbe

Windows 原生色域缩限观察工具。

这个程序的目标很单纯：用一张程序自己绘制的宽色域测试图和一张 `sRGB` 参考图，观察显示器切到 `sRGB` 模式后，宽色域差异是否被正确收回。

## 目录内容

- `Program.cs`: 主程序
- `DisplayColorProbe.csproj`: 项目文件
- `Makefile`: 常用构建命令
- `WINDOWS_APP_README.md`: 详细说明

## 运行逻辑

- 宽色域图按 `Display-P3 -> 当前显示配置 -> 设备 RGB` 转换
- 参考图按 `sRGB -> 当前显示配置 -> 设备 RGB` 转换
- 程序会自动轮询显示 profile
- 界面会显示 `源 / 链路 / 状态` 三块诊断信息

## 依赖

- .NET 8 SDK
- Windows
- 本地 `DisplayP3.icc`

程序会优先从这些位置找 `DisplayP3.icc`：

```text
程序目录
C:\Windows\System32\spool\drivers\color\
```

说明：

- 仓库不跟踪 `DisplayP3.icc`
- 如果你把本地 `DisplayP3.icc` 放在项目目录，构建和发布时会自动复制到输出目录

## 构建

Windows 下：

```powershell
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

类 Unix 环境下：

```bash
make build
make publish
```

发布输出目录：

```text
bin/Release/net8.0-windows/win-x64/publish/
```

## 使用

- `1`: 宽色域源图
- `2`: `sRGB` 参考图
- `Space`: 两张图之间切换
- `F` / `F11`: 全屏
- `Esc`: 退出全屏

## 备注

- 这个工具不依赖浏览器或图片查看器
- 它读取的是 Windows 可见的显示配置/profile 链路，不等于厂商私有面板模式一定会同步暴露给系统
- 更详细的背景和诊断说明见 [WINDOWS_APP_README.md](./WINDOWS_APP_README.md)
