# 第一次用 Git，从 DeskRecall 到你的下一个项目

在文件资源管理器打开项目目录，右键空白处选“在终端中打开”，使用 PowerShell。以下代码分段执行。已有项目不要重复创建。遇到报错先停下来读提示和运行 `git status`。

## 1. 先用眼前的项目读懂历史

以下命令只读，可以直接试。

```powershell
git rev-parse --show-toplevel
git status -sb
git log --oneline --decorate --graph -8
git show --stat 847799d
git diff winforms-original 847799d -- 整理桌面.csproj
```

第一行应该指向“整理桌面”。如果状态只有 `## main`，表示在 main 分支且没有待提交改动。以后有远端时还会显示跟踪分支。日志最上面是最新提交。HEAD 指向正在工作的版本，main 是主分支，feature/wpf 是这次开发用的分支。

这次先执行了 `git init -b main`，创建本地 .git 目录。设置 .gitignore 忽略 bin、obj、artifacts 和私人布局，随后用 git add 选中源码和设计稿，用 git commit 生成第一份快照。

| 标识 | 意义 |
|---|---|
| 5c8adea | 原始 WinForms 版本，包括源码和设计稿 |
| winforms-original | 指向这份原版的固定标签 |
| 847799d | 从 feature/wpf 分支提交的 WPF 迁移 |

最后一条 diff 命令里，减号是旧行，加号是新行。你会看到 UseWindowsForms 换成 UseWPF。按 q 退出长日志。

## 2. 日常只需要理解三个地方

工作区是你正在编辑的文件。暂存区保存你挑出来、打算放进下次提交的内容。本地仓库存放已提交的历史。GitHub 上的远端仓库是可选的另一份副本。

| 想做什么 | 命令 | 重点 |
|---|---|---|
| 看清单 | git status -sb | ?? 新文件，左列为已暂存，右列为未暂存 |
| 看还没选中的修改 | git diff | 未跟踪的新文件不显示内容 |
| 选一个文件 | git add -- README.md | 记录此刻内容，后来再改要重新 add |
| 从一个文件里挑几段 | git add -p | y 选，n 跳过，q 结束 |
| 看这次准备提交的内容 | git diff --cached | 提交前检查隐私和多余文件 |
| 保存版本 | git commit -m "说明这次修改的目的" | 只保存已暂存的内容 |
| 核对 | git log -1 --oneline | 看到新的版本号 |

保存编辑器文件并不会自动提交。提交也不会自动上传。一个提交尽量只解决一件事，方便以后撤销。忽略规则只对尚未跟踪的文件生效。

## 3. 动手练习，在全新目录从零搭一个 WPF 项目

下面只在新练习目录操作。先在 PowerShell 新开一个标签页，执行一次。新目录带时间戳，避免覆盖现有项目。

```powershell
$lab = Join-Path $HOME ("GitLab-" + (Get-Date -Format yyyyMMdd-HHmmss))
New-Item -ItemType Directory -Path $lab
Set-Location -LiteralPath $lab
git init -b main
git config --local user.name "练习者"
git config --local user.email "practice@users.invalid"
dotnet new wpf -n MyFirstApp -o MyFirstApp
dotnet new gitignore
"我的第一个 WPF 项目" | Set-Content -Encoding utf8 README.md
dotnet build .\MyFirstApp
git status -sb
```

确认当前目录是新练习目录，bin 和 obj 没出现在下面的待提交清单中。练习邮箱只用于本地练习。

```powershell
git add -- .gitignore README.md MyFirstApp
git diff --cached --stat
git commit -m "创建能运行的 WPF 空白项目"
git tag start
git status -sb
```

给自己一个小挑战。新建分支并修改说明，观察修改怎样从工作区进入暂存区。每次运行 diff 后都看一眼输出。

```powershell
git switch -c docs/first-run
"运行命令为 dotnet run --project MyFirstApp" | Add-Content -Encoding utf8 README.md
git diff
git add -- README.md
git diff
git diff --cached
git restore --staged -- README.md
git status -sb
Get-Content README.md
```

第二次 diff 没输出，因为修改已暂存。restore --staged 取消暂存，文件里的文字还在。再选一次，提交并合并。

```powershell
git add -- README.md
git commit -m "补充启动方法"
git switch main
Get-Content README.md
git merge --ff-only docs/first-run
Get-Content README.md
git log --oneline --decorate --graph
git diff start HEAD -- README.md
```

切回 main 后新行暂时消失，合并后重新出现。--ff-only 只允许主分支直接前进到开发分支，分支已分叉时会停下。先用 git status 和 git log --all --graph --oneline 检查。遇到合并冲突时，处理冲突标记后再 add 和 commit。决定取消正在进行的合并可用 git merge --abort。

最后仅在练习目录试一次撤销。先确认最近一条确实是“补充启动方法”。

```powershell
git log -1 --oneline
git revert --no-edit HEAD
git log -3 --oneline
Get-Content README.md
```

你应该看见三次提交。revert 创建新提交抵消旧改动，原来的记录还在。关掉练习终端，回到 DeskRecall 的终端。

## 4. 如何找回原项目

仅查看旧源码，不会改动任何文件。

```powershell
git show winforms-original:Program.cs
```

想同时打开两套源码，可在原项目目录执行以下命令，目标目录必须尚不存在。

```powershell
git worktree add --detach ..\DeskRecall-原版 winforms-original
```

另一个办法是在包含备份的目录运行下面命令。即使原项目 .git 损坏，只要备份文件完整，仍能在新目录恢复原版。

```powershell
git clone -b main .\DeskRecall-WinForms.bundle ..\DeskRecall-从备份恢复
git -C ..\DeskRecall-从备份恢复 log -1 --oneline
```

应该看到 5c8adea。这个 bundle 仅含原版。今后提交后可以生成新的完整备份，复制到其他磁盘保存。Git 不包含未提交文件、被忽略的编译输出和桌面布局数据。

```powershell
$backup = "DeskRecall-" + (Get-Date -Format yyyyMMdd-HHmmss) + ".bundle"
git bundle create $backup --all
git bundle verify $backup
```

如果只想取消暂存，用 git restore --staged。若想丢弃未暂存修改，先看 git diff 并另存，再考虑 git restore -- 文件名。未提交的内容可能无法找回。不要随便复制别人的 reset --hard 或 clean -fd 命令。

## 5. 为 GitHub 做准备

本项目仅设置了本地作者 ZHZ 和占位邮箱 ZHZ@users.invalid。以下命令先检查，再按需替换引号中的内容。可在 GitHub 邮箱设置里复制自己账号的 noreply 邮箱。改配置只影响之后的提交，旧提交仍是原来的作者信息。用户名和邮箱是署名，登录 GitHub 需要另行授权。

```powershell
git config --show-origin --get user.name
git config --show-origin --get user.email
git config --local user.name "你的公开署名"
git config --local user.email "你的 GitHub 隐私邮箱"
```

如果希望以后所有新项目都用同一署名，可以把 --local 换成 --global。当前仓库已有的 local 值优先。

准备好公开时，先检查所有历史里的源码、设计稿、个人信息、授权和许可证。不要把密码或密钥放进 Git，删除最新文件不会抹掉以前的提交。先在 GitHub 创建空仓库，初次建议选私有，先不要由网站创建 README、许可证或 .gitignore。复制仓库 HTTPS 地址。

```powershell
git status -sb
git remote -v
git remote add origin https://github.com/你的用户名/DeskRecall.git
git push -u origin main
```

替换用户名再执行。若已有 origin，先核对地址，跳过 add。第一次推送按浏览器提示授权，刷新仓库页核对最新提交。-u 设置跟踪关系，以后用 git push 即可。标签需要单独推送，例如 git push origin winforms-original。其他电脑可用 git clone 加仓库地址下载。

日常顺序建议用 git status 检查状态，在已连接远端且工作区干净时用 git pull --ff-only 同步，再开分支、修改、测试、暂存、审查、提交、合并、推送。GitHub 源码仓库中不用存 bin 和 obj，给普通用户的 EXE 可以单独放在 Releases。
