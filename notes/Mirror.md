# Mirror 🪞

> **"Internet fades, but memories shouldn't."**  
> Mirror 是一个为长期主义者设计的分布式网页归档引擎，旨在对抗互联网的遗忘。

## 📜 缘起：一个分析师的执念 (The Mission)

Mirror 的诞生源于一个再简单不过的初心：**我只想把那些心仪的网站存下来。**

作为一名分析师，我深知“数字记忆”的脆弱。无数曾承载数十年社会讨论、历史新闻和珍贵见解的 BBS 论坛与新闻站，往往因为服务器断电或经营不善而悄然消失。一旦关门，那些未经索引、无备份的信息便彻底湮灭。

我需要回溯：“XX 年，关于这件事最原始的报道和讨论是什么？”为了回答这个问题，我最初只想写个简单的爬虫脚本，但面对数万个深层嵌套的页面、严格的并发限制和海量链接，脚本崩溃了。

**于是有了 Mirror。** 它从一个简单的抓取工具，进化成了一个基于 **ASP.NET Core 8** 和 **PostgreSQL** 构建的、具备工业级可靠性的分布式存档系统。

---

## ✨ 核心特性 (Feature Focus)

Mirror 不做大而全的通用搜索引擎，它专注于为特定站点提供**深度、可靠、可查**的归档。

### 🛡️ 鲁棒的分布式架构 (Distributed & Resilient)
采用 .NET 8 结合 PostgreSQL `SKIP LOCKED` 机制。即使面对数十万页的巨型 BBS 归档，多节点 Worker 也能像工蜂一样高效协作，互不冲突，确保不遗漏任何一个角落。

### 🔗 智能流转状态机 (Workflow-Driven)
抛弃硬编码流程。利用 `next_handler` 路由机制，自动处理从“列表页抓取”到“详情页解析”再到“资源持久化”的全链路。你可以为 Discuz、phpBB 或任何自定义站点轻松定制归档逻辑。

### 🗄️ 冷热数据分层存档 (Hot/Cold Storage Architecture)
专为海量存档设计。活跃任务保持在轻量级 `tasks` 热表中，处理完成的数据自动移入 `tasks_archive`。这保证了即使你正在归档百万级帖子的论坛，系统的调度性能依然维持在毫秒级，且索引始终精简。

### 👁️ 实时监控与热控 (Live Dashboard)
内置基于 jQuery 的轻量级看板。你不仅能看到当前的归档进度，还能在发现目标网站负载过高时，随时通过 Dashboard 远程 **Pause/Resume** 特定站点的采集频率。

### 💾 数据完整性保障 (Data Integrity)
针对网络波动和动态加载，内置了严密的重试机制与错误回溯。Mirror 会自动记录失败上下文，确保每一篇历史新闻都被原汁原味地镜像到本地数据库中。

---

## 🏛️ 分析师视角：构建私有知识库 (For Analysts)

Mirror 赋予了用户构建“私有历史数据库”的能力：
*   **时空回溯：** 对比同一事件在不同年份、不同媒介上的报道差异。
*   **趋势洞察：** 即使原站消失，你依然可以通过本地的 SQL 或 JSON 数据进行全量文本分析。
*   **永久可查：** 所有信息本地化，你的记忆不再受限于第三方网站的生存周期。

---

## 🛠️ 技术底座 (Technical Stack)
*   **Runtime:** .NET 8 (C#)
*   **Database:** PostgreSQL (Core Engine)
*   **ORM:** Dapper (For high-performance queuing)
*   **Routing:** .NET 8 Keyed Services
*   **Frontend:** HTML5 + jQuery (Minimalist dashboard)

---

> **Mirror** 不是在模拟互联网，它是在镜像文明的碎片。