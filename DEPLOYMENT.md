# PhotoViewer 生产部署

- 查询端是 [peers.ryanl.in](https://peers.ryanl.in/)，管理端是 [/admin](https://peers.ryanl.in/admin)。
- 源码在 [RyanStanLin/theCoffeeStudents](https://github.com/RyanStanLin/theCoffeeStudents)。
- 推送到 `main` 后，GitHub Actions 验证 Linux 容器，按提交发布 GHCR 镜像，并通过 GitHub OIDC 部署。其他分支和 Pull Request 运行容器检查。
- `web` 服务运行于 8080 端口。健康检查应返回 HTTP 200 和 `{"status":"ok"}`。[健康检查](https://peers.ryanl.in/healthz)

首次成功发布的提交为 `fd7b40f`。已通过公网验证首页、管理页、前端资源、空库查询和预测接口。[首次部署记录](https://github.com/RyanStanLin/theCoffeeStudents/actions/runs/47328518635)

## 配置与首次登录

| 变量 | 用途 |
| --- | --- |
| `PHOTOVIEWER__ORIGIN` | 生产 HTTPS Origin，也是默认 Passkey RP ID 的来源 |
| `PHOTOVIEWER__DATADIRECTORY` | `/data`，SQLite 和 ASP.NET Data Protection 密钥的持久目录 |
| `ASPNETCORE_TEMP` | `/data`，给 multipart 上传缓冲使用磁盘空间 |
| `PHOTOVIEWER__DEPLOYKEY` | 读取仓库 Actions Secret `PAAS_SECRETS` 中的 `PHOTOVIEWER_DEPLOY_KEY` |

打开管理端，用部署密钥注册自己设备上的 Passkey。查询端启动时为空库，访客可匿名查询。导入人员资料前，先在「访问设置」开启访客密码，并用未登录的窗口确认首页要求密码。照片、导入清单、数据库和密钥应保存在 Git 工作树之外或 Git 已忽略的私密位置。

修改域名会影响已经注册的 Passkey。迁移前先确认部署密钥可用，必要时在新域名上重置管理员凭据。

## 更新、备份与恢复

应用使用 `viewer-data` 命名卷保存 `viewer.sqlite`、SQLite WAL 和 `key-ring/`。升级时旧、新容器短暂共用卷，SQLite 表结构改动需要兼容两版，并在升级前备份。卷名保持稳定，换卷名会启动另一份空库。

每个 Web 容器预留 320 MiB。滚动更新期间，当前容器和候选容器同时计入平台预算。平台拒绝候选部署时，当前发布继续提供服务。

仓库 Actions 的 **PaaS operations** 提供以下操作。

| 操作 | 用途 |
| --- | --- |
| `status`、`history` | 查当前发布与历史版本 |
| `logs` | 选择 `web` 检查服务日志 |
| `rollback` | 填入过去的 release ID，切回该版本的镜像和配置。SQLite 内容仍使用当前卷 |
| `backup`、`backups`、`download-backup` | 备份、查询和下载加密卷备份。备份可能短暂停写，安排在空闲时段 |
| `restore` | 按备份 ID 恢复数据。核对目标并安排维护窗口，确认框使用 `RESTORE <repository ID>` |

管理端会以每段最多 8 MiB 上传 ZIP 和文件夹，再提交整批导入。上传暂存文件位于数据卷，成功导入后清理。未完成的上传会在后续导入时清理过期暂存文件。调用 API 上传大批次时使用分块接口。发布失败时查看相应 Actions 作业，先根据报错区分测试、镜像、容量和健康检查问题。
