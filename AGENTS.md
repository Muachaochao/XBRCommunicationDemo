# XBR 多会话开发规范

## 开始工作

一个会话独占一个 Git Worktree 和一个分支。以会话打开的工作树根目录为操作范围。阅读当前目录的本文件与任务涉及的源码，执行以下检查。

```powershell
git rev-parse --show-toplevel
git branch --show-current
git status --short --branch --untracked-files=all
git worktree list
```

核对任务、路径和分支。发现目录不符、分支被占用、来源不明的修改或未完成的合并时，停止写入，记录文件清单并与负责该目录的会话核实。恢复旧会话时重新检查，重新读取准备编辑的文件。只读检查可以使用其他工作树。

## 目录与负责范围

同一项目目录下的 `worktrees` 保存各工作树。下列目录均从工作树根目录打开，每个目录最多一个会话写入。

- `sdk` 使用 `feature/standalone-sdk`。自主研发版负责 `standalone/`、`tools/Test-XbrIndependent.ps1` 和 `docs/INDEPENDENCE.md`。通过 `standalone/Xbr.slnx` 构建。独立源码、发布包和运行过程均不得依赖 HSL、兼容版工程或原版资源。
- `compat` 使用 `feature/cip-browser`。HSL 兼容版负责根目录下的 `src/`、`probes/` 和兼容版专用工具。通过 `XBRCommunicationDemo.slnx` 构建。需要 HSL 时用 `tools/Set-HslReferences.ps1` 在本工作树准备本地引用，保留原授权和署名。
- `ui` 使用 `feature/desktop-ui`，从兼容版建立。负责分配给界面会话的 `src/Xbr.Desktop/` 视图、主题和交互测试。开始前明确文件，兼容版会话暂停编辑这些文件。完成后向兼容版提交变更。
- `protocols` 使用 `feature/protocol-drivers`，从自主研发版建立。负责分配给协议会话的 `standalone/src/Xbr.Sdk/` 驱动及对应测试。开始前明确驱动和文件，自主研发版会话暂停编辑这些文件。完成后向自主研发版提交变更。
- `verify` 使用 `test/integration`。集成会话负责合并、两版回归、发布，以及 `AGENTS.md`、根目录 `README.md`、`docs/ACCEPTANCE.md`、`docs/baseline/`、共享解决方案和公共构建文件。其他会话交接涉及这些文件的变更。

两个版本分别管理。界面或协议任务需要单独合入某一版本时，从该版本的已确认提交创建专用任务分支和新工作树，避免将另一版本的提交带入。已有分支合并前检查共同祖先及提交范围。需要增加会话时，集成会话登记新目录、分支、基准提交和负责文件。

## 保护代码与运行环境

- 原工作树 `upstream-source` 保存分流前的本地修改，保持只读。禁止在该目录编译、切换分支、暂存、提交、拉取或清理。备份保存在工作树之外，恢复验证使用新的空目录。
- 禁止覆盖或删除其他会话的文件，禁止使用 Git 回滚代码。禁止执行 `git reset --hard`、`git clean`、`git restore`、`git checkout -- <文件>`、`git stash` 和强制推送。工作树共享引用与 stash。不得自行删除工作树、分支或锁文件。
- 每个工作树单独使用 `bin/`、`obj/`、`artifacts/`、本地依赖和测试配置。中间文件放入该工作树受忽略的目录。禁止提交本机路径、密钥、授权文件、第三方 DLL、发布包、临时日志或个人配置。
- 无实物时使用本机回环与独立动态端口。每个会话只终止自己启动的进程。记录测试环境，区分模拟器验证和现场设备验证。测试不得覆盖其他会话的证据或占用其端口。

## 验收与交接

1. 自主研发版在本工作树执行 `dotnet build standalone/Xbr.slnx -c Release`、`./tools/Test-XbrIndependent.ps1 -VectorsOnly` 与对应的 SDK、桌面测试。兼容版执行相关工程构建、协议回环及桌面测试。生成基准文件的操作由集成会话统一执行。
2. 逐项检查工作区差异和新增文件，使用 `git add -- <文件路径>` 只暂存本次负责的文件。禁止 `git add .`、`git add -A` 和 `git commit -a`。提交前执行 `git diff --cached --name-status`、`git diff --cached --check` 和 `git diff --cached`。提交后复查工作区。
3. `origin` 对应自有仓库，`upstream` 仅供读取，`master` 保留为上游参考。仅推送当前负责的任务分支。集成会话审查差异并在 `test/integration` 完成两版验收。稳定分支 `avalonia-ui` 通过审核后的 Pull Request 更新。
4. 每次交接给出工作树路径、分支、提交编号、变更范围、测试结果、未完成项目及下一步。旧会话重新开始写入前确认目录已交接。
