# 镜花水月 多账号登录启动器（Jing-Hua-Login）

基于 Minecraft Console Client（MCC）定制的 Windows 64 位多账号挂机启动器（支持 1.12.2 镜花水月 · 考古二区）。

## 直接下载（完整绿色便携包）

- **Windows 64 位完整包（71.5 MB，解压运行后自动在线升级到最新版）**：
  [点击直接下载 MCC-Multi-SOCKS5-Windows-x64.zip](https://github.com/ITZhuang-shiy/Jing-Hua-Login/releases/download/v1.0.0/MCC-Multi-SOCKS5-Windows-x64.zip)
- **原始直链**：
  https://github.com/ITZhuang-shiy/Jing-Hua-Login/releases/download/v1.0.0/MCC-Multi-SOCKS5-Windows-x64.zip
- **所有历史版本与更新日志**：
  https://github.com/ITZhuang-shiy/Jing-Hua-Login/releases

> 首次使用请下载上方完整包，**完整解压到同一文件夹**后双击运行 MCC-Multi-ProxyDiagnostics.exe（无需安装额外 .NET 运行库）。启动后会自动检测最新 Release 并一键在线升级到最新版。

## 主要功能

- **无上限多账号一键直连**：支持本地保存多个账号，勾选后一键批量直连登录，无单 IP 数量限制。
- **一键回城压缩换矿（智能兑换红铭碎末）**：在「运行会话」点击 **「一键换矿」**（或单账号窗口点 **「换矿」**），自动回城并走到 矿物压缩 NPC 前打开「矿石压缩-智能版Beta」，对「红铭碎末」执行 **Shift+右键智能兑换**，实时反馈兑换数量并在完成后自动走回挂机点。
- **游戏内邮箱一键邮寄（自动从空间戒指/储物空间取出）**：在「运行会话」底部填入收件人 ID 与物品名称（默认 红铭碎末，支持多个逗号分隔），点击 **「一键邮寄」** 后会自动先打开「储物空间」整组取出匹配物品到背包（支持自动翻页及多轮取出），再自动打开邮箱分批寄给目标收件人；单账号窗口内也支持单独邮寄。
- **意外断开 5 分钟自动重连**：账号意外掉线后自动进入 5 分钟倒计时重连；单会话窗口支持随时取消或点击「立即重连」。
- **自动切服与寻路 / 手动移动**：自动切入「镜花水月考古二区」并前往挂机点 (48, 70, 102)，打开会话窗口后可用键盘 WASD / 空格控制角色移动。
- **GitHub Releases 自动更新**：启动自动检查新版本并支持一键增量下载、覆盖安装与重启。

## 隐私与安全说明

- 账号密码及邮寄收件人配置仅保存在用户本机 %LOCALAPPDATA%\MccMulti\ 并采用 Windows DPAPI 本机加密，不会上传到任何服务器。