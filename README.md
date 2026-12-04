# PhotoViewer

ASP.NET Core 10 Minimal API，使用 SQLite 存储人员、原图、预览、搜索索引及访问设置。

## 启动

需要 .NET 10 SDK 和 Node.js 22+。先构建前端，再启动 API。请使用 `http://localhost:5080/` 打开查询端，`http://localhost:5080/admin` 打开管理端。Passkey 需要使用与后端配置相同的 Origin。

```sh
npm --prefix web ci
npm --prefix web run build
export PhotoViewer__DeployKey="$(openssl rand -hex 32)"
dotnet run
```

修改前端时可在另一终端运行 `npm --prefix web run watch`，然后刷新页面。构建结果写入 `wwwroot/`，由 ASP.NET Core 与 API 同源提供。管理端首次打开时，用部署密钥注册 Passkey。

前端固定使用 [PolyUI v20261204+2](https://github.com/RyanStanLin/PolyUI/releases/tag/v20261204%2B2)。查询端采用照片主题色渐变、搜索补全和候选列表，管理端提供人员管理、批量导入与导出和访问设置。

开发环境的 OpenAPI 在 `/openapi/v1.json`。用 [PhotoViewer.http](PhotoViewer.http) 可以查看请求示例。请将部署密钥保存到部署环境的 secret 中。

| 配置 | 用途 |
| --- | --- |
| `PhotoViewer__DeployKey` | 必填。首次注册和重置管理员 Passkey 时使用 |
| `PhotoViewer__Origin` | WebAuthn 和前端的对外 Origin。生产环境须用 HTTPS，例如 `https://photos.example.com` |
| `PhotoViewer__RelyingPartyId` | 可选。默认是 Origin 的主机名 |
| `PhotoViewer__DataDirectory` | 持久化目录，默认是 `./data`。同时保留 `viewer.sqlite` 和 `key-ring/`，访客令牌才能在重启或迁移后继续使用 |
| `PhotoViewer__TrustedProxy` | 可选。填写直接连接后端的反向代理 IP，使限流使用代理转发的客户端 IP |
| `ASPNETCORE_URLS` | 生产环境的后端监听地址，例如 `http://127.0.0.1:5080` |

生产环境先执行上面的前端构建，再用 `dotnet publish -c Release` 生成包含 `wwwroot/` 的部署目录。由 HTTPS 反向代理将页面、静态资源和 API 转发到同一服务，并将请求体上限设为至少 514 MiB，给 512 MiB 批次的 multipart 封装留出空间。数据目录只授予应用运行账户访问权限。进程停止后可备份整个数据目录。

本仓库的 Ryanl PaaS 配置、自动发布、首次登录和数据恢复步骤见 [生产部署手册](DEPLOYMENT.md)。

## 查询与照片

| 方法 | 路径 | 用途 |
| --- | --- | --- |
| GET | `/api/people?q=王&limit=30&offset=0` | 分页列表，省略 `q` 可浏览全部。响应里的 `nextOffset` 为下一页起点，末页为 `null` |
| GET | `/api/predict?q=Ry&limit=10` | 返回排序后的人员及补全文字 |
| GET | `/api/people/{id}` | 人员详情 |
| GET / HEAD | `/api/people/{id}/photo` | 原图 |
| GET / HEAD | `/api/people/{id}/photo/preview` | 生成好的 WebP 预览 |
| GET | `/healthz` | 存活检查 |

查询支持姓名、英文名及中文姓名的拼音任意位置匹配，英文字母忽略大小写。拼音匹配时可带声调或空格，例如 `Wáng xiǎo` 会命中 `王小明`。原文和拼音均通过 SQLite 索引匹配，单个汉字和两个英文字母也走索引。预测先排序完全匹配，再排前缀匹配，最后排中间匹配。其他条件相同的前缀中，较长的名字排在前面，所以输入 `Ry` 会返回 `Ryan`、`Rya`，`completion` 为 `"an"`。只有第一名匹配从开头开始、且还有文字可加时，`completion` 才有值。`matchStart` 和 `matchLength` 是 `matchedValue` 中的 UTF-16 索引及长度，可直接给 JavaScript 的 `slice` 使用。

每位人员只有一张照片。上传时生成最长边 128 像素的 WebP 预览，保留比例和 EXIF 方向，并返回 `dominantColor`（例如 `#D03020`）。预览与原图支持 `ETag`。接受静态 JPEG、PNG、WebP，单张最多 20 MiB 和 3,000 万像素。原图以原始字节返回，包括原文件中的元数据。

## 管理人员、导入和导出

| 方法 | 路径 | 请求 |
| --- | --- | --- |
| POST | `/api/people` | Multipart 字段 `name`、`englishName`、`gender`、`grade`、`birthDate`，以及文件 `photo` |
| PUT | `/api/people/{id}` | 同样的人员字段，作为 JSON |
| PUT | `/api/people/{id}/photo` | Multipart 文件 `photo` |
| DELETE | `/api/people/{id}` | 删除人员、两种图片和索引 |
| POST | `/api/import/zip` | Multipart 文件 `archive` |
| POST | `/api/import/folder` | Multipart 文件，字段名是相对路径 |
| GET | `/api/export/zip` | 管理员下载包含全体人员和原始照片的 `photoviewer-batch.zip` |

`englishName` 可省略，其余人员字段必填。`gender` 和 `grade` 为字符串，`birthDate` 使用 `YYYY-MM-DD`。

批次目录或 ZIP 内容如下。ZIP 也可包在一个外层文件夹内。

```text
batch.json
img/
  wang.png
```

```json
{
  "people": [
    {
      "name": "王小明",
      "englishName": "Ryan",
      "gender": "男",
      "grade": "12",
      "birthDate": "2008-04-15",
      "photoPath": "img/wang.png"
    }
  ]
}
```

文件夹接口的前端可用 `<input type="file" webkitdirectory>`。对每个文件，从 `file.webkitRelativePath` 去掉选中的外层目录名，然后 `formData.append(relativePath, file)`，例如使用 `batch.json` 和 `img/wang.png` 两个字段名。

批量接口会创建新记录并返回 `count` 和 `personIds`。同名记录可以共存，重复导入会新增记录。每批最多 2,000 人，清单和引用的图片合计最多 512 MiB，ZIP 文件最多 512 MiB，清单最多 2 MiB。任意人员资料或图片失败时整批回滚。

管理端通过 `/api/import/uploads` 自动分块上传。API 客户端可先提交 `format` 与按拼接顺序排列的 `parts`（每项包含 `name` 和 `length`），再按返回的 `chunkBytes` 切分文件字节。以从 0 开始的顺序发送 `PUT /api/import/uploads/{id}/chunks/{index}`，然后发送 `POST /api/import/uploads/{id}/complete` 将批次加入后台队列。轮询 `GET /api/import/uploads/{id}/status`，其中 `result` 为空表示仍在处理。管理页可继续上一份已上传的批次。

在管理端的「批量导出」可下载 ZIP。单批导出的根目录包含 `batch.json` 和 `img/`，可直接用 ZIP 接口重新导入。资料超过单批上限时，导出会生成 `batch-0001/`、`batch-0002/` 等目录。解压后可用文件夹接口逐批导入，每个目录各有一份清单和对应原图。

## 管理员 Passkey

| 方法 | 路径 | 请求 |
| --- | --- | --- |
| GET | `/api/admin/status` | 返回 `registered` |
| POST | `/api/admin/passkey/register/options` | `{"deployKey":"..."}`，首次注册 |
| POST | `/api/admin/passkey/reset/options` | `{"deployKey":"..."}`，更换 Passkey |
| POST | `/api/admin/passkey/login/options` | 空请求体 |
| POST | `/api/admin/passkey/{register\|reset\|login}/verify` | `{"challengeId":"...","credential":{...}}` |
| POST | `/api/admin/logout` | 清除当前浏览器的管理员 Cookie |

`options` 返回 `{challengeId, publicKey}`。前端用 `PublicKeyCredential.parseCreationOptionsFromJSON(publicKey)` 解析注册或重置选项，再调用 `navigator.credentials.create({publicKey: options})`。登录时用 `parseRequestOptionsFromJSON` 和 `navigator.credentials.get`。随后把 `challengeId` 和 `credential.toJSON()` 一起 POST 到对应的 `verify`。注册、重置和登录验证成功均返回 204，并建立管理员 Cookie。每个挑战只能用一次，5 分钟失效。重置成功时旧 Passkey 与旧管理员会话同时失效，之后仍只有一个管理员。浏览器 API 可参考 [WebAuthn 规范](https://www.w3.org/TR/webauthn-3/)。

## 访客 Passcode

| 方法 | 路径 | 用途 |
| --- | --- | --- |
| GET | `/api/access/status` | 返回 `passcodeEnabled`、`canView`、`isAdministrator` |
| POST | `/api/access/unlock` | 传入 `{"passcode":"..."}`，成功返回 `{"token":"..."}` |
| PUT | `/api/access/passcode` | 管理员设置或更换密码 |
| DELETE | `/api/access/passcode` | 管理员关闭密码保护 |

部署后默认开放查询和照片。开启密码后，访客前端可把令牌存到浏览器的 `localStorage`，并在后续查询、预测和图片请求中带上 `Authorization: Bearer <token>`。通过 `fetch` 带令牌读图片，再把 `URL.createObjectURL(await response.blob())` 给 `<img>`。组件释放时调用 `URL.revokeObjectURL`。管理员可凭 Cookie 直接访问。

服务端对访客令牌无到期时间，关闭密码后匿名访问恢复，之后再设密码时旧令牌失效。管理操作只接受管理员 Cookie，访客令牌仅授予查看权限。
