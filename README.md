# DeskRecall · 桌面布局助手

适用于 Windows x64 的 WPF 桌面图标布局工具。每个显示配置默认有三个存档，支持新增、改名和删除。预览以色块表示图标位置，鼠标悬停查看名称。

## 首次使用

1. 在当前屏幕上摆好图标。选一个空槽，点“保存当前布局”。完整配置和图标名称、位置保存在本机。
2. 按 Win + P 切换 Windows 显示模式。顶部自动显示检测结果。回到有存档的配置时，系统托盘会发出提醒，是否显示取决于 Windows 通知设置。用户点击恢复后才会移动图标。
3. “自动整理”会要求确认，目前使用系统默认排列。误操作后可按 Ctrl + Z。历史记录按配置保留最近 10 份。历史中的“覆盖前”和“删除前”可恢复到桌面，再另存到空槽。
4. 最小化后双击托盘图标重新打开。点窗口的 × 退出程序。

新版数据位于 `%LOCALAPPDATA%\DesktopLayoutAssistant\wpf-layouts.json`。旧版 `layouts.json` 保持只读。通过“设置 → 导入旧版存档”将选中记录复制到新槽。旧版可能缺少屏幕和缩放信息，先核对，恢复前建议保存当前桌面。请勿将布局数据上传到公开仓库。

## 构建与检查

Windows x64，.NET 10 SDK，在项目目录打开 PowerShell。

```powershell
dotnet build -c Release
dotnet run -c Release
```

关闭应用后运行测试和打包。

```powershell
dotnet run --project tests/DeskRecall.Tests.csproj -c Release -- --render
dotnet publish -c Release -o artifacts/win-x64
```

测试使用模拟图标和临时目录，输出 `artifacts/WPF.png`。附加 `--display` 可读取当前显示模式并统计旧版存档数量。打包生成的 `artifacts/win-x64/DeskRecall.exe` 自带运行时。

### 实机检查图标坐标

需要核对当前桌面时，在本机单独运行以下命令。

```powershell
dotnet run --project tests/DeskRecall.Tests.csproj -c Release -- --display --snapshot
```

测试会读取真实图标和本机存档，比较同一显示配置下各槽和历史记录。输出只显示数量，same 表示位置相同，moved 表示位置改变，missing 表示已缺失，added 表示新增。快照写入独立临时目录，回读后自动清除。测试不会对真实图标执行整理、恢复或撤回。

如果要验证恢复，先保存布局，手动挪动一个图标，运行检查，确认对应槽显示 moved=1。恢复后应为 moved=0，撤回后应回到 moved=1。保持其他图标和显示设置不变，最后再恢复一次。

## 当前限制

只按原坐标恢复。新版根据显示模式、设备编号、位置、分辨率和 DPI 等信息区分配置，换端口或驱动可能新建一组存档。顶部显示主屏分辨率。按图标显示名和重复序号匹配，缺失项跳过，新增项不主动移动，位置冲突未自动避让。Windows 自动排列、网格对齐及同名图标可能影响结果。真实图标恢复与多屏热插拔尚需实机验证。

[Git 入门与本项目版本练习](Git入门.md)
