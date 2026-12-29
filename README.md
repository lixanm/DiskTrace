# 盘迹 DiskTrace

**v0.5.0 · Windows 11 x64 · WPF / .NET 10**

盘迹用多层矩形图展示文件夹占用。再次扫描同一磁盘后，可以查看哪些文件变大、哪个目录腾出了空间，以及还有多少变化缺少证据。支持本机固定 NTFS 卷，扫描和历史记录均在本机完成。

## 下载与运行

[**DiskTrace 0.5.0 · GitHub Packages**](https://github.com/lixanm/DiskTrace/pkgs/nuget/DiskTrace)　·　[构建与校验记录](https://github.com/lixanm/DiskTrace/actions/runs/52421349796)

包页面公开可见。下载需要先按 [GitHub 的 NuGet 认证说明](https://docs.github.com/zh/packages/working-with-a-github-packages-registry/working-with-the-nuget-registry) 配置包源 `https://nuget.pkg.github.com/lixanm/index.json`。只下载时使用具有 `read:packages` 权限的个人访问令牌（classic）。完成配置后，在 PowerShell 中使用 NuGet CLI 下载并解压。

```powershell
nuget.exe install DiskTrace -Version 0.5.0 -Source https://nuget.pkg.github.com/lixanm/index.json -OutputDirectory .
Set-Location .\DiskTrace.0.5.0\tools
```

如果已取得 `.nupkg` 文件，也可以把它改名为 `.zip` 并解压，打开其中的 `tools` 文件夹。

- **免安装版**　双击 `DiskTrace.exe`，无需另装 .NET。
- **安装版**　运行 `DiskTrace-0.5.0-x64.msi`，安装到当前用户的开始菜单。
- **校验**　在 `tools` 目录运行 `Get-FileHash .\DiskTrace.exe, .\*.msi`，将结果与 `SHA256.txt` 和构建记录核对。当前构建未做代码签名。

## 开始使用

1. 第一次打开时，点击「查看多层目录图」试用模拟目录，或选中本机磁盘后点「开始扫描」。
2. 在「当前占用」单击色块查看实际分配量。双击进入目录，按 `Alt + ↑` 返回。按 `F11` 放大图表，按 `Esc` 还原。通过「全部文件夹」可查找面积太小或为空的目录。
3. 右击方块选择「在资源管理器中打开」。文件夹会直接打开，文件会在父目录中被选中。也可以复制完整路径。模拟数据只开放复制和应用内浏览。
4. 按 `F5` 再次扫描。在「空间变化」中核对增长和减少，点击「未解释差额」查看可单独核实的部分。在「扫描历史」里选择起点，逐份或连续播放。
5. 在右上角齿轮的「外观」中切换浅色和深色，选择会保留到下次启动。窗口标题和设置页显示当前版本。

[查看完整使用说明](https://github.com/lixanm/DiskTrace/blob/main/packaging/使用说明.txt)

## 从源码构建

在 Windows 11 x64 上安装支持 `net10.0-windows` 的 .NET SDK、.NET 10 桌面运行时和 PowerShell 7。在本机 NTFS 目录中执行以下命令。首次还原运行库和 WiX 工具时需要访问 NuGet。

```powershell
git clone https://github.com/lixanm/DiskTrace.git
Set-Location DiskTrace
pwsh -File .\build.ps1
```

脚本会编译解决方案、运行回归测试，再生成 Windows x64 自包含程序、便携 ZIP 和当前用户安装包。运行 `release\DiskTrace-0.5.0-win-x64\DiskTrace.exe` 即可试用。发布产物不纳入 Git。

| 命令 | 用途 |
| --- | --- |
| `pwsh -File .\build.ps1 -TestOnly` | 编译并运行核心、NTFS 和 WPF 交互测试 |
| `pwsh -File .\build.ps1 -TestOnly -RunBenchmarks` | 加跑十万和百万条合成记录、真实临时文件的扫描基准 |
| `pwsh -File .\build.ps1 -WithoutMsi` | 只制作自包含程序和便携 ZIP |
| `pwsh -File .\packaging\Verify.ps1` | 核验版本、便携目录、ZIP 和 MSI 管理解包结果，不执行安装 |
| `pwsh -File .\packaging\Pack.ps1` | 使用 .NET SDK 10 或更高版本将已构建的文件打成 NuGet 包，并核对清单和 SHA-256。此命令只在本地生成文件 |
| `pwsh -File .\packaging\VerifyCapacity.ps1` | 将卷、分区与整盘字节数同 Windows 读数逐项核对 |
| `python .\examples\check_cases.py` | 使用 Python 3 标准库复核 21 组对比样例 |

硬链接或权限测试受限时，可加 `-SkipNtfs` 跳过核心测试中的原生文件系统部分。WPF 测试仍依赖本机 NTFS 卷。测试在 `work` 内生成样本和日志。自动化的资源管理器测试调用 Windows 解析真实临时文件的标识，在最终弹窗前核对参数。剪贴板测试使用独立接收器。

## 发布到 GitHub Packages

在 `main` 上更新版本、应用清单和使用说明后，可从 [Actions](https://github.com/lixanm/DiskTrace/actions/workflows/packages.yml) 手动运行发布。推送版本或打包配置变更时，只有以 `[publish] ` 开头的提交标题会触发自动发布。工作流在 Windows 上构建、测试并核对安装包，使用临时令牌上传 `DiskTrace`，再检查版本和仓库关联。同一版本不会被覆盖。

仓库只跟踪源码、构建和验证所需文件。截图、原型、交接材料、扫描历史及本地构建结果保留在本机。首次构建前可用 `git ls-files -ci --exclude-standard` 检查是否存在已跟踪的排除项。

## 读数与隐私

- 容量明细分别显示物理硬盘、卷所在区段和文件系统卷。卷已用和空闲来自同一次采样。实际分配量与逻辑长度分列，硬链接按对象去重。
- 卷已用变化减去可比文件的净变化得到差额。两次都有读数时，盘迹会单列同卷历史文件和 Windows 保留空间的变化。受限目录、系统元数据和扫描期间的其他写入可能留下无法定位的部分。
- 扫描读取文件元数据，跳过目录链接、离线占位文件及不可访问的内容。应用不上传文件路径，不删除被扫描的原文件。
- 历史含文件名及路径，保存在 `%LOCALAPPDATA%\DiskTrace\History`。每卷保留最近 7 份，全库预算 1 GiB。每日记录默认关闭，仅在应用运行时生效。设置页可移除或清空历史。
- 历史记录中的项目可能已变化。打开前会核对卷、对象标识、创建时间和类型。无法核实时仍可复制原始记录中的路径。

## 工程结构

| 目录 | 内容 |
| --- | --- |
| [src/DiskTrace](src/DiskTrace) | WPF 桌面窗口、矩形图、主题、回放及资源管理器菜单 |
| [src/DiskTrace.Core](src/DiskTrace.Core) | NTFS 元数据、容量、快照、文件身份检查及变化分析 |
| [tests](tests) | 原生文件系统、数据模型、回放几何和 WPF 控件回归 |
| [examples](examples) | 内置演示和测试使用的合成数据 |
| [packaging](packaging) | WiX 安装描述、使用说明和验证脚本 |

应用版本来自 [Directory.Build.props](Directory.Build.props)。发布时同步更新应用清单和使用说明，验证脚本检查三者与程序文件是否一致。Windows 集成使用 [Shell 的目录浏览操作](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/nf-shellapi-shellexecutew)、[文件选中接口](https://learn.microsoft.com/en-us/windows/win32/api/shlobj_core/nf-shlobj_core-shopenfolderandselectitems)和[窗口标题栏外观属性](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwmwindowattribute)。
