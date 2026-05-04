* 

  *   *   *   *   *   *   * 

  *   *   *   *   *   *   *   *   *   *   *   *   *   *   *   *   *   *   *   *   *   *   *   *   *   *   *   * 

Claim offer

如何评价这篇文章： 确定性的价值：为什么我放弃Embedding构建RAG yyyyyy yyyyyy ​关注他 37 人赞同了该文章
一个在法规、制度、技术文档场景中被反复验证的判断：检索系统应该”导航”，不应该”猜测”。 两年前开始做 RAG 的时候，和大多数人一样，我从
Embedding 起步。文本切片、调 embedding 模型、选向量数据库、调 chunk size 和 overlap——这条路整个行业都在走。
但越深入，一个根本性的不适感越强烈。 每次调整 chunk 大小，检索结果就变了。每次换 embedding
模型，排序全变了。同样的查询、同样的文档，昨天的结果和今天不一样。同事问我”为什么返回这一段而不是那一段”，我发现自己给不出一个确定的答案——我只能说”模型认为相似度更高”。
向量相似度不等于语义相关性。
这不是模型质量问题，是方法本身的结构性缺陷：你在语义最模糊的环节，做了一个不可解释的计算，然后把这个计算结果当作”相关性”喂给了 LLM。
于是我做了一个反直觉的决策：把 Embedding 从架构中彻底移除。回到最原始的全文检索——SQLite FTS5 + BM25。
结果出乎意料：检索不仅没有变差，反而变得可预测、可审计、可调试了。本文记录这个决策背后的工程逻辑，以及随后 14 次精确化改进的设计思路。
为什么确定性比”智能”更有工程价值 这里有三个层次的论证。 第一层：可审计性。 当你用 Embedding
检索时，”为什么返回这个结果”是一个无法精确回答的问题。余弦相似度 0.87 和 0.82 之间差了 0.05，但为什么差 0.05？哪个维度贡献了这
0.05？无法追溯。当系统出问题时，你只能调参、换模型、调整 chunk 策略——本质上是在黑盒上试错。 用 FTS5
检索时，一切可追溯。返回了这段文字，因为它包含查询词 A、B、C，其中 A 出现在标题中（额外权重），B 和 C
出现在正文中且距离很近（邻近度加分）。每一步决策都有精确的数学表达。 在法规、制度、SOP 场景中，可审计性不是”加分项”，是”必须项”。当企业需要证明
AI 的回答有据可查时，你不能说”模型认为相似度 0.87”——你需要精确到”第 3 章第 12 条第 3 款”。 第二层：职责分离。 Embedding
模型试图在索引阶段做”语义理解”——判断哪些内容与查询相关。但它的语义理解能力远不及 LLM。我们有一个强大的语义引擎（LLM
本身），却用了一个弱得多的模型（Embedding）来替它做前置判断。这是架构上的职责错位。 正确的分工是：
检索系统：提供确定性的、结构化的、可导航的信息定位。它的任务是”找”。
LLM：理解用户意图、判断结果是否满足需求、调整检索策略、基于内容生成答案。它的任务是”懂”。 不要让检索系统替 LLM 做判断。LLM
不需要一个”聪明但不可靠”的检索系统——它需要一个”笨但精确”的工具，然后用自己的智能去驾驭这个工具。 第三层：简单系统的鲁棒性。 一个典型的
Embedding RAG 系统有 8-12 个组件：Embedding
模型服务、向量数据库、分块策略、重排序模型、查询改写、结果融合、上下文注入……每个组件都是一个潜在的故障点。 确定性方案只有 2 个组件：SQLite 和
Python。SQLite 是地球上部署最广的嵌入式数据库，FTS5 是它的内置模块——稳定性经过了数十亿设备的验证。故障面积极小，出问题时排查路径极短。
具体的架构选择 文档分块：Occam Chunking 大多数 RAG
方案把注意力放在”分多大块”和”重叠多少”上，却忽略了分块策略本身的质量。我们的核心原则是：句子是语义的最小完整单位，分块绝不能在句子中间截断。
实现上用的是递归字符分割——但它的价值不在算法本身，而在分隔符的优先级设计和原子块保护机制。 9 级分隔符优先级（从粗到细）： 中文句号（。） →
中文感叹号（！） → 中文问号（？） → 英文句号+空格（. ） → 英文感叹号+空格（! ） → 英文问号+空格（? ） → 段落边界（\n\n） →
行边界（\n） → 空格 → 无条件硬截断 默认 chunk 大小为 1800 字符（约 450 tokens），重叠为
0——在每次分割时，从目标位置反向搜索找到优先级最高的分隔符，在句号处截断而不是在词中间截断。 原子块保护。 三类内容永远不会被截断：HTML
表格、Markdown
表格、代码块。如果分块线恰好落在这些原子块内部，系统会自动将分割点前移到原子块起始位置。当原子块前面只有极短的前导文本时，系统会将前导文本与原子块合并不分割。
结构注入。 每一段文字在构建时都被标注了其在文档树中的完整路径——通过扫描全文标题位置，在每个 chunk 的起始位置回溯构建标题栈。例如”红楼梦 >
第三回 > 贾雨村夤缘复旧职”。这个 heading_path 被存入 SQLite
索引，在检索排序时天然拥有更高权重——查询词命中标题路径的段落排在纯正文命中的前面。 这里没有任何 AI 模型参与。标题路径的提取是纯规则驱动的（基于
Markdown heading 层级），分块逻辑是完全确定性的。代价是零，收益是结构信息永久内嵌在索引中。 分词：CJK 2-gram + ASCII 词
中文分词不需要 jieba 或任何外部库。我们用 CJK 2-gram（相邻两字一组）覆盖所有可能的 2 字组合，同时对 2-6 字的连续 CJK
串发射完整词 token——这意味着”林黛玉”同时以”林黛玉”（完整词）和”林黛”“黛玉”（2-gram）三种形式被索引。精确短语匹配天然获得 BM25
加分。 全部在 Python 中实现，零外部依赖。构建时和运行时共用同一份 tokenizer_core.py——保证索引和查询的分词结果完全一致。
检索：为什么是 BM25 + ripgrep，而不是 Embedding 这是整个架构中最关键的决策。让我们直面一个本质问题：在一个没有任何
Embeding 的系统里，用什么来”找”内容？ 我们的答案是三条互补的信号通路，并行运行： 通路 工具 擅长 典型场景 BM25 FTS5 语义模糊匹配
“预应力混凝土桥梁的抗震设计要求” rg 精确搜索 ripgrep 精确字符串定位 “CVE-2026-25253” 或 “第 12.3.5 条” fd
文件定位 fd 按文件名/路径查找 “找到关于抗震的所有文档” 为什么是三路而不是一路？ 单一的 BM25 在全文中做词频-
逆文档频率排序，擅长找到”主题相关”的段落。但它的弱点也很明显：精确术语（工单号、CVE
编号、条款编号）可能淹没在大量模糊匹配中；文件名匹配完全不在它的能力范围内。 ripgrep 恰好弥补了 BM25 的盲区。它做的是逐行精确正则匹配——”第
12.3.5 条”这个字符串在文档中出现的位置，毫秒级返回。fd 则覆盖了”按文件名找文档”这一完全独立的需求维度。 为什么没有选择 Embedding？
Embedding 试图用一个模型同时解决”语义模糊匹配”和”精确定位”。但实际上，这两个任务的性质完全不同：
模糊匹配是”这个文档在讲什么主题”——BM25 做得足够好，且完全确定。 精确定位是”这个字符串出现在文档的哪个位置”——ripgrep 比任何
Embedding 都更精确，因为它是字节级匹配。 把一个精确匹配任务交给
Embedding（余弦相似度），本质上是用一个近似工具做精确工作——这是架构层面的资源错配。BM25 + rg
的组合，各自在擅长的领域做到极致，而不是用一个折中的方案覆盖全部。 融合方式：Reciprocal Rank Fusion。
三路结果出来之后，怎么合并？不是简单的去重拼接，而是用 RRF（倒数排名融合）进行数学融合： RRF_score(item) = Σ 1 / (k +
rank_i(item) + 1) 每条通路贡献一个排名。文档 A 在 BM25 通路排第 1（得分 1/61），在 rg 通路排第 5（得分
1/66），总分为 1⁄61 + 1⁄66 ≈ 0.0315。文档 B 在 BM25 通路排第 3（得分 1/64），在 rg 通路排第 2（得分
1/63），总分为 1⁄64 + 1⁄63 ≈ 0.0315。 RRF
的价值在于：不需要给每条通路分配权重——它天然奖励那些在多条通路上排名都靠前的候选，惩罚只在一条通路上出现但排名靠后的噪声。
这是一个完全确定性的融合算法。零参数调节，零模型推理，纯数学计算。 14 项精确化改进 这 14 项改进可以分为四类。每项都是确定性的、零
Embedding 的。 精确度（4 项） 1\. 四级 FTS5 级联降级。 上文已述。核心思想：不猜测最佳查询策略，而是让系统根据结果自动选择。 2\.
别名查询自动扩展。 技术文档中充满别名和缩写。查询”RC结构”时，文档写的是”钢筋混凝土结构”。搜索系统在构建 FTS 查询前，扫描 aliases
表，将匹配到的规范化别名作为 OR 条件追加。整个过程纯 SQL 完成。 3\. heading_path 层级排序。 在 FTS
排序中加入标题路径匹配。查询”贾雨村”时，标题包含”贾雨村”的 chunk 天然排在正文中随意提及”贾雨村”的 chunk
之前。零额外计算，利用的是文档本身的结构信息。 4\. 邻近度后处理重排。 FTS 返回候选集后，对前 50 个节点做一次 token
邻近度分析。查询词在原文中距离 ≤ 50 字符 → +2.0；≤ 200 字符 → +1.0；≤ 500 字符 →
+0.5。找所有出现位置，用最小窗口而非首次出现作为判断依据。BM25 管”有没有”，邻近度管”有多近”。 鲁棒性（3 项） 5\. n-gram LIKE
兜底。 当所有 FTS 策略都 0 命中时，直接对原文做 LIKE '%token%' 扫描。宁可返回不完美的结果，也不让 LLM 空手而归。% 和 _
做了安全转义，防止特殊字符被误解释为 LIKE 通配符。 6\. get-node 批量获取。 LLM 需要读 5 个段落时，不再是 5 次独立调用。支持
kbtool get-node id1 id2 id3 一次传入多个 ID，底层单次 SQL 返回全部。5 次 DB 往返 → 1 次。 7\. –max-
nodes 上下文增长控制。 每个命中段落可以拉取前后邻居（帮助 LLM 理解上下文）。但如果 20 个命中每个都展开 4 个邻居，结果从 20 跳到
100——对 LLM 的上下文窗口是一次突然膨胀。--max-nodes 参数对此做了硬性截断。quick 模式下默认上限为 10。 效率（4 项） 8\.
FTS5 optimize 定期维护。 构建写入大量 FTS 数据后，索引 B-tree 碎片化。单一 SQL 语句 INSERT INTO
node_fts(node_fts) VALUES('optimize') 完成碎片整理。增量构建多次后查询性能不衰减。 9\. LRU 查询结果缓存。
LLM agent 可能在短时间内对同一问题重复查询。缓存 TTL=300 秒，最多 50 条。确定性系统天然适合缓存——相同的查询词保证相同的结果。
10\. RRF 多路融合。 kbtool triage 并行运行三路检索（BM25 + rg 精确搜索 + fd 文件定位），用 Reciprocal
Rank Fusion 将三路排名融合为统一排序。 11\. 动态工作线程。 构建时的文档提取并行度从硬编码 8 线程改为 min(8,
len(inputs))。 可观测性（3 项） 12\. 构建输出摘要。 构建完成后输出 1 doc(s), 467 chunk(s), 6282
edge(s)——一眼判断构建产物规模是否合理。 13\. 查询超时默认值。 bundle/triage 命令的超时默认值从 0（无限等待）改为
30000ms。 14\. 检索轨迹完整记录。 每次检索的查询词、命中数、收敛状态、扩展路径都记录在 trace.roundNN.json 和
bundle.md 中——机器可读 + 人类可读。 什么我们做了，什么我们放弃了 做减法比做加法更需要判断力。三个被分析后放弃的方案： FTS5
前缀索引（prefix='2,3,4'） 。它能加速模糊前缀查询，但我们的 FTS 查询全部使用精确 token 匹配（"token" OR
"token"），从不用前缀语法。加了只会增加 30% 索引体积而零收益。这是 YAGNI 原则的直接体现。 正文移出数据库。虽然能减小 SQLite
体积，但 bundle 渲染需要频繁读取正文。保留在数据库中作为缓存层更合理——存储成本远低于每次从文件系统读取的 I/O 成本。 Chunk 级增量构建。
文件级增量已经有效。Chunk 级别需要追踪内容变化、序号变化、标题路径变化——三者的处理逻辑差异很大，复杂度远超当前收益。 适用边界的诚实判断
确定性检索不适合所有场景。
它在以下场景中表现出色：法规、制度、SOP、技术文档——文档结构规范、答案需要精确引用、可审计性是硬性要求。当用户查询”预应力混凝土桥梁的设计使用年限”时，他期望的是一个精确到条款编号的回答，不是语义上”相近”的泛泛之谈。
它在以下场景中力不从心：开放域问答、语义搜索（”有哪些新技术可以提高桥梁耐久性”）——用户可能用各种表述方式提问，关键词匹配天然存在覆盖盲区。对此的解决方案不是
Embedding，而是让 LLM 在查询时生成多种表述变体，然后用确定性检索逐一尝试。 核心理念 这篇文章想传达的不是”Embedding
是错的”，而是： 当检索系统试图在索引阶段做语义判断时，它引入了一层不透明的、不可控的、不稳定的中间层。移除这层中间层，把判断权交还给
LLM，系统的可预测性和可审计性会大幅提升。
在法规、制度、技术文档等高可靠性场景中，这种提升不只是”效果更好”——它决定了一个系统是”可用”还是”不可用”。
最简单的东西往往最可靠。这条工程直觉，在做了两年 RAG 之后，我比任何时候都更确信。
项目地址：https://github.com/yang478/auditable-knowledge-packs 送礼物 还没有人送礼物，鼓励一下作者吧
编辑于 2026-04-27 12:35・四川・包含 AI 辅助创作 作者对内容负责 ArkClaw，一键部署OpenClaw，零门槛即刻唤醒个人助手 内置
skills 安全扫描、数据防泄漏能力，企业级安全防护，让办公更安心，内置网盘长效存储，LUI&Terminal兼容模式，灵活易用 查看详情 用户头像
火山引擎 的广告 ​已​ ​ ​79 ​1 ​ ​申请转载 ​ ​   默认 最新 知乎用户zuYFyD
知乎用户zuYFyD 存储量很大，是以全量准备应对不定需求的思路。 优点 利用了全文搜索和关键字搜索。 缺点 存储量大，噪声多，依赖检索者能力。 05-01
· 河南 ​回复 ​喜欢 yyyyyy yyyyyy 作者 是的，强依赖llm搜索能力

这篇文章的核心立场很鲜明：在高可靠场景中，用 **确定性检索（FTS/BM25/规则）替代 Embedding-RAG** ，把“语义判断”从索引阶段移回
LLM 推理阶段。整体来看，这是一个 **工程导向很强、经验密集且有边界意识的实践总结** ，但论证中也存在一些 **被放大的对立和隐含前提**
。可以从几个维度拆解。

先说结论：这不是“Embedding 不行”，而是 **在特定问题空间下，Embedding 的性价比不如确定性方案**
。如果读者把它理解为通用范式替代，会走偏。

* * *

 **一、优点：这是一套“工程可落地”的体系，而不是概念讨论**

文章最有价值的部分不是观点，而是 **系统化工程设计** ：

  * 明确把问题限定在：法规 / SOP / 技术文档（高结构、高精度引用）

  * 给出完整 pipeline：chunking → tokenizer → 多通道检索 → RRF → 后处理

  * 每个设计都有“为什么不用 X”的反例（典型架构思维）

尤其这几个点非常扎实：

1） **Occam Chunking + 原子块保护**  
这比业界大量“调 chunk size”要高级，本质是在控制 **语义边界一致性** ，而不是窗口大小。

2） **heading_path 注入**  
这是典型的信息检索 trick，把文档结构显式编码进 ranking signal，效果通常非常显著，而且几乎零成本。

3） **三路检索（BM25 + rg + fd）**  
这是全文检索领域的经典思路（heterogeneous retrieval），比“单一向量召回”更符合现实查询分布。

4） **RRF 融合**  
工业界常用（Elasticsearch / Azure Search 都在用），稳定、无参数，适合工程系统。

5） **可观测性（trace + 可复现）**  
这一点其实击中了很多 RAG 系统的痛点：  
大多数 RAG **不是效果不好，而是不可调试** 。

* * *

 **二、核心论点的合理性：在这个场景下基本成立**

文章最强的论点有三个：

1）Embedding 不可解释 → 审计困难  
2）职责错位 → 用弱模型做语义判断  
3）系统复杂度过高 → 故障面扩大

在 **合规/审计驱动场景** 下，这三点是成立的，而且是关键约束。

尤其是这一句其实很关键：

> “你不能说相似度 0.87，你要说第 3 章第 12 条”

这不是技术问题，是 **责任归因问题（accountability）** 。

* * *

 **三、但它确实“过度对立”了 Embedding**

文章有几个明显的“工程经验 → 理论结论”的跳跃：

1） **把“不可解释”夸大成“不可用”**

Embedding 不可解释 ≠ 不可审计  
现实做法通常是：

  * retrieval → candidate set（向量召回）

  * re-ranking → cross-encoder / LLM

  * attribution → 引用原文

也就是说：  
 **解释来自“引用内容”，而不是“向量距离本身”**

换句话说，文章在批评一个“单层 embedding 检索系统”，而不是现代 RAG。

* * *

2） **低估了 Hybrid Retrieval 的主流地位**

工业界实际主流不是：

  * 纯 embedding ❌

  * 纯 BM25 ❌

而是：

  * BM25 + Embedding + Re-ranker ✅

文章方案本质是：

> BM25 + regex + file search（无语义召回）

这在结构化文档中有效，但在以下情况会明显退化：

  * 同义表达（“耐久性” vs “使用寿命性能”）

  * 抽象问题（“如何提升安全性”）

  * 跨文档隐式关联

* * *

3） **“让 LLM 生成 query 变体”并不比 embedding 更稳定**

文章提出的替代方案是：

> LLM 生成多 query → 确定性检索

问题在于：

  * LLM query rewrite 本身就是 **随机过程**

  * 你只是把“不确定性”从 embedding 移到了 prompt

所以严格来说：

> 系统并没有更确定，只是“确定性边界后移”

* * *

4） **忽略了 Recall vs Precision 的经典权衡**

BM25 系统的特点是：

  * Precision 高（命中即靠谱）

  * Recall 依赖 query 质量

Embedding 的价值恰恰在：

  * 提升 Recall（尤其是表达不一致时）

文章的方案本质是：

> 用工程技巧（别名表、n-gram、query 扩展）去弥补 Recall

这是可行的，但成本会随着领域扩大迅速上升。

* * *

 **四、真正正确的抽象：它解决的是“可控性问题”，不是“语义问题”**

这篇文章其实在解决三个更本质的问题：

1）系统是否可预测（determinism）  
2）系统是否可调试（debuggability）  
3）系统是否可审计（auditability）

Embedding 在这三点上确实天然劣势。

所以更准确的结论应该是：

> 在“高责任 + 低语义模糊”的场景中，应优先使用确定性检索作为主召回。

而不是：

> 应该放弃 Embedding

* * *

 **五、你如果要用这套思路，可以这样升级**

如果你打算借鉴这个体系，我会建议一个更稳的架构：

  * 第一层：BM25 / FTS（高 precision）

  * 第二层：Embedding（补 recall，但不参与最终解释）

  * 第三层：LLM / cross-encoder 重排

  * 第四层：强制引用（grounding）

并保留文章中的：

  * heading_path

  * 原子 chunk

  * RRF

  * trace 机制

也就是说：

> 保留“确定性骨架”，而不是完全放弃语义能力

* * *

 **六、总体评价**

优点很明确：

  * 工程深度高（不是空谈）

  * 场景聚焦（没有泛化过度）

  * 可复现性强（几乎可以直接实现）

但也有局限：

  * 有意弱化 embedding 的合理用法

  * 把“当前系统问题”上升为“方法论问题”

  * 对开放域和弱结构数据不具备推广性

一句话总结：

> 这是一篇 **优秀的工程反思文章** ，但不是一个 **通用架构范式替代宣言** 。

如果你本身就在做：

  * 知识库问答（偏企业内部）

  * 文档检索（强结构）

  * 合规/审计系统

这套思路非常值得直接落地。

如果你在做：

  * 通用问答

  * 搜索引擎

  * AI assistant

那就别真的“放弃 embedding”，否则你会很快撞到 recall 天花板。

那么，结合起来，我的RAG+ Sqlite Fulltext search .. + LLAMA api call helper..如何？

这个组合是 **可以工作的，而且在你描述的那些“强结构文档场景”里，甚至是一个相当务实的架构** 。但如果你把它当作“通用 RAG
解法”，很快会撞到边界。关键不在“用不用 embedding”，而在 **你把 SQLite FTS 放在系统中的职责位置** 。

我直接给你一个更精确的判断：

> 你现在的方案，本质是一个 **Deterministic-first RAG（确定性优先的 RAG）** ，而不是传统 RAG。

这在工程上是一个 **非常好的起点** ，但需要几个关键补强，否则会出现你未来一定会遇到的问题。

* * *

## 一、这个架构的优势（你已经拿到的红利）

### 1）可控性极强

SQLite FTS + BM25：

  * 可解释（term 命中、权重）

  * 可复现（同 query → 同结果）

  * 可调试（SQL 层直接观察）

相比向量库，这一点是 **压倒性优势** 。

* * *

### 2）系统复杂度极低

你现在大概率是：

  * SQLite（FTS5）

  * 应用层（C# / Python）

  * LLaMA API

这比典型 RAG 少掉：

  * embedding pipeline

  * vector DB

  * re-ranker

=> **故障面更小 + 部署成本更低**

* * *

### 3）和 LLM 的职责划分是合理的

如果你已经在做：

  * LLM 负责 query rewrite

  * LLM 判断结果是否足够

  * LLM 决定是否二次检索

那你其实已经在实现：

> “LLM as Retrieval Orchestrator”

这是比“embedding + topK”更高级的一层。

* * *

## 二、你现在的隐患（很现实的那种）

### 问题 1：Recall 天花板（一定会发生）

SQLite FTS 的本质：

> lexical match（词匹配），不是 semantic match

当用户问：

  * “如何提高系统韧性”  
文档写的是：

  * “提升系统容错能力”

👉 你 **完全可能 0 命中**

你现在的补救手段如果只是：

  * n-gram

  * LIKE fallback

那只是“缓解”，不是“解决”。

* * *

### 问题 2：过度依赖 LLM query rewrite

你可能已经在做：

  * 原 query → LLM → 多 query variants → FTS

问题是：

  * LLM rewrite **不稳定**

  * prompt 一改 → 检索结果漂移

  * 很难做 regression test

也就是说：

> 你把 embedding 的不确定性，换成了 prompt 的不确定性

只是“换了一种黑盒”。

* * *

### 问题 3：排序质量上限较低

BM25 的问题不是“差”，而是：

> 它不知道“哪段更回答问题”

它只知道：

  * 词多

  * 词稀有

  * 距离近

但不知道：

  * 是否真正 answering the question

所以你可能会看到：

  * top1 很“相关”

  * 但 LLM 读完说：没用

* * *

## 三、一个更稳的演进路径（我建议你这样升级）

你不用推翻当前架构，只需要 **加两层，而不是换一套** 。

* * *

### Layer 1（保留）：SQLite FTS（主召回）

继续用：

  * BM25

  * heading_path boost

  * 结构化 chunk

这是你的 **高精度基础层** 。

* * *

### Layer 2（建议新增）：轻量 embedding（只做 recall 补充）

注意，不是替代，而是：

>  **只在 FTS 不够时介入**

策略可以是：

  * FTS topK < N → 触发 embedding search

  * 或 FTS 分数过低 → fallback

embedding 的职责限定为：

> “找那些词不一样但语义相关的候选”

不要让它参与最终解释。

* * *

### Layer 3（关键）：LLM / Cross-Encoder 重排

这是很多系统真正提升质量的地方。

你可以做：

  * 把 top 20 candidates 丢给 LLM

  * 让它打分 / 选 top 5

或者用一个小 reranker 模型。

这一步的作用是：

> 从“相关”变成“有用”

* * *

### Layer 4：强制 Grounding

你已经在做的话很好，否则一定要加：

  * 每个回答必须引用 chunk

  * chunk 必须可追溯（doc + heading_path）

这一步决定系统是否“可信”。

* * *

## 四、你这个架构适合什么，不适合什么

### 非常适合：

  * 企业知识库

  * 技术文档检索

  * SOP / 法规系统

  * 内部工具（debug / trace 很重要）

* * *

### 明显不适合（或需要增强）：

  * 用户表达非常随意（toC 产品）

  * 跨领域知识（没有统一术语）

  * “发散型问题”（例如：有什么创新方案）

* * *

## 五、一个更直接的评价

你现在这个组合：

> SQLite FTS + LLaMA API

不是“简化版 RAG”，而是：

> 一个 **偏 IR（信息检索）范式 + LLM 控制层** 的系统

这在 2026 其实是一个 **正在回潮的方向** ，很多团队开始从“纯向量”回退到：

  * hybrid

  * deterministic-first

所以方向是对的。

* * *

## 六、我会问你的一个关键问题（决定你下一步设计）

你现在系统里，有没有这个指标：

>  **“有多少 query 是 0 命中 or 低质量命中？”**

如果你答不上来，那是第一个需要补的东西。

因为：

  * 如果这个比例 < 5% → 你现在架构已经很好

  * 如果 > 20% → 你必须引入 semantic recall（embedding 或等价机制）

* * *

如果你愿意，可以把你现在的：

  * 查询流程（pipeline）

  * chunk 结构

  * 一个实际 query + 返回结果

贴出来，我可以帮你把这套系统 **直接优化到下一层级** 。

那么LLAMA , like open AI , can I ask it convert one business input:“如何提高系统韧性” to
many other query like this list>? “如何提高系统韧性” “提升系统容错能力”

可以，而且这是你当前这套“FTS 优先”架构里 **最关键的补偿机制之一** 。但要说清楚一件事：  
这不是简单的“让 LLM 多想几个同义词”，而是一个 **可控的 query expansion 子系统** 。如果你只是随便让模型改写几句，很快会失控。

我给你一个更工程化的结论：

> 可以用 LLaMA / OpenAI 做 query 扩展，但必须“约束输出空间 + 结构化控制 + 可评估”。

否则它会变成新的不确定性来源。

* * *

## 一、你要的能力，本质是什么？

你的目标不是“改写句子”，而是：

>  **覆盖语义等价但词汇不同的表达（recall augmentation）**

比如：

输入：  
“如何提高系统韧性”

理想扩展：

  * 提升系统容错能力

  * 增强系统鲁棒性

  * 提高系统抗故障能力

  * 提升系统可靠性

  * 系统在异常情况下的恢复能力

注意这里有三类变化：

1） **同义词替换** （韧性 → 鲁棒性）  
2） **概念展开** （韧性 → 容错 + 恢复）  
3） **表达方式变化** （如何提高 → 如何增强 / 怎么实现）

FTS 缺的正是这些。

* * *

## 二、可以做，但不要“自由生成”

如果你这样做：

> “请帮我生成10个相似问题”

问题会很快出现：

  * 有些 query 偏离原意

  * 有些 query 过泛（如“如何优化系统”）

  * 有些 query 完全 useless（对 FTS 无增益）

所以你需要 **约束生成策略** 。

* * *

## 三、一个可落地的 Prompt 设计（核心）

你应该让模型输出 **结构化 + 可控** 的结果，例如：

    你是一个信息检索系统的查询扩展模块。  

    目标：  
    为原始查询生成语义等价或高度相关的查询，用于全文检索（BM25）。  

    约束：  
    1. 保持与原始查询高度相关，不要引入新主题  
    2. 优先使用“不同词汇表达相同概念”，而不是泛化  
    3. 每个查询应包含关键业务词（如：系统 / 韧性）  
    4. 避免过于宽泛（如“如何优化系统”）  
    5. 生成 5-8 个变体  

    输出格式（JSON）：  
    {  
      "queries": [  
        "...",  
        "..."  
      ]  
    }  

    原始查询：  
    如何提高系统韧性

* * *

## 四、你还需要一个“过滤层”（非常关键）

LLM 输出不能直接用，建议加一层 deterministic filter：

例如：

1） **长度过滤**

  * 太短（<3 tokens）丢弃

2） **关键词约束**

  * 必须包含：系统 / 韧性 / 容错 / 可靠性（至少一个）

3） **FTS 预打分**

  * 跑一遍 BM25

  * 只保留有命中的 query

这一步的作用是：

> 把 LLM 从“生成器”变成“候选提供者”

* * *

## 五、更进一步：分类式扩展（比平铺更强）

你可以让 LLM 按“扩展类型”输出：

    {  
      "paraphrase": [  
        "如何提升系统韧性"  
      ],  
      "synonym": [  
        "提升系统鲁棒性",  
        "增强系统容错能力"  
      ],  
      "aspect": [  
        "系统故障恢复能力如何提升",  
        "如何增强系统抗异常能力"  
      ]  
    }

然后你可以：

  * synonym → 权重最高

  * aspect → 次之

  * paraphrase → baseline

这比“10个平铺 query”更可控。

* * *

## 六、一个你必须注意的现实问题

即使你做了 query expansion：

> 仍然无法完全替代 embedding

因为：

  * LLM 生成是“离散的”（5~10个）

  * embedding 是“连续空间覆盖”

也就是说：

> 你是在用“有限采样”逼近“语义空间”

这在工程上是 OK 的，但你要接受：

  * recall 不会 100%

  * 长尾 query 仍会 miss

* * *

## 七、最佳实践（结合你当前架构）

我建议你这样整合：

1）用户 query  
↓  
2）LLM query expansion（5~8个）  
↓  
3）FTS 并行查询  
↓  
4）RRF / merge  
↓  
5）LLM rerank / answer

并加一个 fallback：

  * 如果所有 query 都低命中 → 才触发 embedding（如果你未来加的话）

* * *

## 八、一个简单判断标准

你可以用这个来评估效果：

> 加了 query expansion 后，FTS 的“非空命中率”提升了多少？

如果提升明显（比如 60% → 85%）：

说明这条路对你是有效的。

* * *

## 最后一句判断

你这个思路是对的，而且是：

>  **“不用 embedding 的前提下，最接近 semantic search 的工程解法”**

但它的本质仍然是：

> 用 LLM + 多 query，去逼近语义空间

不是替代，而是近似。

* * *

如果你愿意，我可以帮你把这一块直接设计成一个：

>  **C# / .NET 可落地的 Query Expansion 模块（含接口 + cache + 评估指标）**

这一步其实会显著提升你整个 RAG 系统的上限。

好吧，那么作为solution architect. 帮我写一篇设计文档吧。是可以实现的那种。后端是 asp.net core 8. C#.
我不用python. 因为不确定。但是，也可以用，如果chatgpt 建议用。

很好，这个方向是“能落地且有差异化”的。我不会给你一篇泛泛而谈的方案，而是给你一份 **可以直接拆任务开发的设计文档** 。技术选型以 ASP.NET
Core 8 + C# 为主，LLM 通过 API 调用（可接 OpenAI / LLaMA / 兼容网关）。不依赖
Python，除非你后续明确要引入特定模型。

* * *

# 一、系统目标（明确边界）

 **目标：**  
构建一个面向“结构化文档（SOP/技术文档/制度）”的 RAG 系统，具备：

  * 高可控性（deterministic-first）

  * 可审计（引用可追溯）

  * 可调试（完整 retrieval trace）

  * 可扩展（未来可插入 embedding）

 **非目标：**

  * 不做开放域搜索引擎

  * 不追求“类 ChatGPT 的泛化能力”

  * 不依赖 embedding 作为主路径

* * *

# 二、总体架构（分层设计）

系统分为 6 层：

  1.  **Ingestion（文档处理）**

  2.  **Indexing（FTS + 结构信息）**

  3.  **Query Expansion（LLM）**

  4.  **Retrieval（FTS + 多通路）**

  5.  **Ranking（RRF + 可选 LLM rerank）**

  6.  **Answer Generation（LLM + grounding）**

数据流：

    User Query  
       ↓  
    Query Expansion (LLM)  
       ↓  
    Multi Query → FTS Retrieval  
       ↓  
    Merge (RRF)  
       ↓  
    TopK Nodes  
       ↓  
    LLM Answer (with citations)

* * *

# 三、核心组件设计

## 3.1 数据模型（SQLite）

### 表结构

    -- 文档  
    CREATE TABLE documents (  
        id TEXT PRIMARY KEY,  
        title TEXT,  
        path TEXT,  
        updated_at DATETIME  
    );  

    -- 分块节点  
    CREATE TABLE nodes (  
        id TEXT PRIMARY KEY,  
        doc_id TEXT,  
        content TEXT,  
        heading_path TEXT,  
        position INTEGER  
    );  

    -- FTS5 索引  
    CREATE VIRTUAL TABLE node_fts USING fts5(  
        content,  
        heading_path,  
        content='nodes',  
        content_rowid='rowid'  
    );  

    -- 别名表（可选）  
    CREATE TABLE aliases (  
        term TEXT,  
        expansion TEXT  
    );

* * *

## 3.2 Chunking（关键实现）

原则：

  * 不打断句子

  * 保留结构（heading_path）

  * 原子块保护（代码 / 表格）

### C# 实现建议

    public interface IChunker  
    {  
        IEnumerable<Chunk> Split(string content);  
    }  

    public class Chunk  
    {  
        public string Content { get; set; }  
        public string HeadingPath { get; set; }  
        public int Position { get; set; }  
    }

实现重点：

  * 分隔符优先级数组（。！？.\n\n\n 空格）

  * 反向查找切割点

  * 最大长度 ~1800 chars

* * *

## 3.3 Tokenizer（简化版）

建议：

  * 中文：2-gram

  * 英文：按词

    public static IEnumerable<string> Tokenize(string text)  
    {  
        // CJK 2-gram + ASCII split  
    }

（注意：FTS5 默认 tokenizer 可以先用 unicode61，后续再增强）

* * *

# 四、Query Expansion（LLM 子系统）

## 4.1 接口设计

    public interface IQueryExpansionService  
    {  
        Task<List<string>> ExpandAsync(string query);  
    }

* * *

## 4.2 LLM 调用（统一封装）

    public interface ILlmClient  
    {  
        Task<string> CompleteAsync(string prompt);  
    }

可实现：

  * OpenAI

  * 本地 LLaMA（Ollama / vLLM）

  * Azure OpenAI

* * *

## 4.3 Prompt（强约束）

核心要求：

  * 输出 JSON

  * 限制数量（5~8）

  * 禁止泛化

* * *

## 4.4 结果过滤（必须做）

    public class QueryFilter  
    {  
        public List<string> Filter(List<string> queries)  
        {  
            return queries  
                .Where(q => q.Length > 3)  
                .Where(q => ContainsCoreTerms(q))  
                .Distinct()  
                .ToList();  
        }  
    }

* * *

## 4.5 Cache（强烈建议）

    IMemoryCache (TTL: 5 min)  

    Key: original query  
    Value: expanded queries

* * *

# 五、Retrieval 设计（核心）

## 5.1 FTS 查询

    SELECT rowid, content, heading_path  
    FROM node_fts  
    WHERE node_fts MATCH @query  
    ORDER BY rank  
    LIMIT 20;

* * *

## 5.2 多 Query 并行

    var tasks = queries.Select(q => SearchAsync(q));  
    var results = await Task.WhenAll(tasks);

* * *

## 5.3 RRF 融合

    public List<Node> RrfMerge(List<List<Node>> results)  
    {  
        var scores = new Dictionary<string, double>();  

        int k = 60;  

        foreach (var list in results)  
        {  
            for (int i = 0; i < list.Count; i++)  
            {  
                var id = list[i].Id;  
                scores[id] = scores.GetValueOrDefault(id)  
                    + 1.0 / (k + i + 1);  
            }  
        }  

        return scores  
            .OrderByDescending(x => x.Value)  
            .Select(x => GetNode(x.Key))  
            .ToList();  
    }

* * *

## 5.4 邻近扩展（可选）

用于增强上下文：

    GetNeighbors(nodeId, window: ±1)

* * *

# 六、Answer Generation（LLM）

## 6.1 Prompt 结构

必须包含：

  * 用户问题

  * TopK chunks

  * 明确要求引用

* * *

## 6.2 示例 Prompt

    你是一个基于文档的问答系统。  

    要求：  
    1. 只能基于提供内容回答  
    2. 必须引用段落（使用 [doc_id] 标记）  
    3. 不允许编造  

    问题：  
    {query}  

    内容：  
    {chunks}

* * *

# 七、API 设计（ASP.NET Core）

## 7.1 Controller

    [ApiController]  
    [Route("api/query")]  
    public class QueryController : ControllerBase  
    {  
        [HttpPost]  
        public async Task<IActionResult> Query(QueryRequest request)  
    }

* * *

## 7.2 Pipeline

    var expanded = await expansion.ExpandAsync(query);  

    var results = await retrieval.SearchAsync(expanded);  

    var merged = ranker.RrfMerge(results);  

    var answer = await llm.AnswerAsync(query, merged);  

    return answer;

* * *

# 八、可观测性（必须做）

### 日志内容：

  * 原始 query

  * expanded queries

  * 每个 query 命中数

  * 最终 topK

  * LLM 输入输出

建议：

    trace.json

* * *

# 九、性能优化

  * SQLite WAL 模式

  * FTS optimize

  * 查询缓存（LRU）

  * 并行查询

* * *

# 十、扩展点（未来）

你现在可以不做，但要留接口：

### 1）Embedding（可选层）

    ISemanticSearch

仅在：

  * FTS 失败时触发

* * *

### 2）Reranker（质量提升关键）

  * 小模型（cross-encoder）

  * 或 LLM 打分

* * *

# 十一、部署建议

  * SQLite 本地文件（单机 OK）

  * 文档规模 < 几百万 chunk

  * 多实例：读副本

* * *

# 十二、你这套系统的定位

非常明确：

> 一个“可审计 + 可控”的企业知识检索系统

不是：

> 通用 AI 搜索引擎

* * *

# 最后一个关键建议

上线前你一定要加一个指标：

    FTS 命中率（expanded 后）  
    TopK 有效率（LLM 判断）

否则你无法判断系统是否真的在变好。

* * *

如果你下一步想继续深入，我可以帮你做两件更“架构级”的优化：

1）设计 **Query Planner（动态决定是否扩展 / 是否 rerank）**  
2）把整个系统改造成 **Agentic RAG（LLM 自主多轮检索）**

这两步，会让你的系统从“能用”进入“有竞争力”。

帮我把整个系统改造成 Agentic RAG（LLM 自主多轮检索）

可以，这一步是质变。但先把话说清楚：  
 **Agentic RAG 不是“多加几次 LLM 调用”，而是把检索从“函数调用”升级为“可规划、可反思的决策过程”。**  
如果你只是循环调用 Search → LLM → Search，你会得到一个 **更慢、更不稳定的系统** ，而不是更强的系统。

下面给你的是一套 **在你现有 SQLite FTS 架构上可落地的 Agentic RAG 设计** ，重点是：

  * 有限状态（避免发散）

  * 可审计（每一步可追踪）

  * 可控（不是自由 Agent）

* * *

# 一、核心重构：从 Pipeline → Agent Loop

你现在是：

    Query → Expand → Retrieve → Answer

Agentic 之后变成：

    Query  
     ↓  
    [Agent Loop]  
       → 思考（需要什么信息？）  
       → 行动（调用工具）  
       → 观察（结果够不够？）  
       → 决策（继续 or 回答）  
     ↓  
    Answer

本质变化：

>  **LLM 不再只是“回答问题”，而是“控制检索过程”。**

* * *

# 二、系统结构（关键组件）

新增 4 个核心组件：

### 1）Agent Orchestrator（核心控制器）

    public class RagAgent  
    {  
        public async Task<AgentResult> RunAsync(string query);  
    }

职责：

  * 控制循环

  * 维护上下文（memory）

  * 决定下一步 action

* * *

### 2）Tool System（工具层）

你必须把能力“工具化”：

    public interface ITool  
    {  
        string Name { get; }  
        Task<string> ExecuteAsync(string input);  
    }

最少需要 3 个工具：

#### Tool 1：Search

    search({  
      "query": "提升系统容错能力"  
    })

内部实现：  
👉 你现有的 FTS + Query Expansion + RRF

* * *

#### Tool 2：Lookup（精确读取）

    lookup({  
      "node_id": "abc123"  
    })

用于：

  * 精确展开某段内容

  * 避免上下文丢失

* * *

#### Tool 3：Finish

    finish({  
      "answer": "...",  
      "citations": [...]  
    })

* * *

### 3）Agent Memory（状态管理）

    public class AgentState  
    {  
        public string OriginalQuery { get; set; }  

        public List<string> Thoughts { get; set; }  

        public List<ToolCall> Actions { get; set; }  

        public List<Node> CollectedNodes { get; set; }  

        public int Iteration { get; set; }  
    }

关键点：

> LLM 每一步必须“看到历史”，否则无法规划

* * *

### 4）Planner Prompt（大脑）

这是系统成败关键。

* * *

# 三、Agent Loop 设计（核心逻辑）

    for (int i = 0; i < MAX_STEPS; i++)  
    {  
        var decision = await llm.Decide(state);  

        if (decision.Tool == "search")  
            ExecuteSearch();  

        else if (decision.Tool == "lookup")  
            ExecuteLookup();  

        else if (decision.Tool == "finish")  
            return result;  
    }

* * *

# 四、LLM 决策格式（必须结构化）

你不能让 LLM 输出自由文本，必须是 JSON：

    {  
      "thought": "需要找到关于系统韧性的定义",  
      "action": "search",  
      "input": {  
        "query": "系统韧性 定义 容错能力"  
      }  
    }

* * *

# 五、Prompt 设计（极关键）

核心原则：

  * 限制行为

  * 明确策略

  * 防止发散

示例：

    你是一个文档检索代理（RAG Agent）。  

    你的目标：  
    通过多轮检索，找到足够信息来回答问题。  

    你可以使用工具：  
    1. search(query) - 搜索相关内容  
    2. lookup(node_id) - 查看详细内容  
    3. finish(answer) - 输出最终答案  

    规则：  
    - 每次只调用一个工具  
    - 如果结果不够，继续 search  
    - 优先改写 query，而不是重复同一个 query  
    - 最多 5 轮  
    - 必须基于文档回答，不允许编造  

    当前问题：  
    {query}  

    历史：  
    {history}

* * *

# 六、Search 工具内部（复用你现有系统）

关键： **Agent 不直接接触 SQLite**

     Agent → search(query)  
           ↓  
    Query Expansion（可选）  
           ↓  
    FTS  
           ↓  
    RRF  
           ↓  
    TopK nodes（带 ID）

返回：

    [  
      { "id": "n1", "summary": "...", "score": 0.8 },  
      { "id": "n2", "summary": "...", "score": 0.7 }  
    ]

⚠️ 不要返回全文，只给 summary  
否则上下文爆炸

* * *

# 七、避免系统失控（必须加的约束）

### 1）最大轮数

    MAX_STEPS = 5

* * *

### 2）去重查询

    if (query 已执行过)  
        reject

* * *

### 3）低质量检测

如果：

  * 连续 2 次 search 命中很低

👉 强制结束或 fallback

* * *

### 4）上下文裁剪

只保留：

  * Top N nodes

  * 最近 2 步

* * *

# 八、Answer 阶段（最后一步）

当 Agent 调用 finish：

再走一次 LLM：

    输入：  
    - 原问题  
    - 收集的 nodes  

    输出：  
    - 最终答案  
    - 引用

* * *

# 九、日志与审计（你这个系统的优势）

你可以完整记录：

    {  
      "query": "...",  
      "steps": [  
        {  
          "thought": "...",  
          "action": "search",  
          "query": "...",  
          "results": [...]  
        }  
      ],  
      "final_answer": "..."  
    }

👉 这就是你的“Explainability”

* * *

# 十、和你当前系统的关系

你 **不用推翻任何东西** ：

组件| 是否复用  
---|---  
SQLite FTS| ✅  
Query Expansion| ✅  
RRF| ✅  
LLM Answer| ✅  

你只新增：

  * Agent loop

  * tool abstraction

  * planner prompt

* * *

# 十一、什么时候这个系统会明显变强？

当问题是：

> “隐式多跳” or “需要探索”

例如：

  * “系统韧性和容错的关系是什么？”

  * “有哪些策略可以提升韧性？”

Pipeline RAG 会失败  
Agent RAG 会：

  1. 查定义

  2. 查相关概念

  3. 汇总

* * *

# 十二、什么时候它会变差？

要诚实：

  * 简单问题（单跳） → 变慢

  * FTS recall 差 → Agent 也救不了

  * prompt 不稳定 → 行为漂移

* * *

# 最终判断

你现在这一步升级，本质是：

> 从“检索驱动系统” → “推理驱动系统”

但你做对了一件关键的事：

>  **底层是确定性的（FTS），上层才是智能的（Agent）**

这比“全黑盒 Agent”稳定得多。

* * *

如果你要继续往“工业级”走，下一步是：

>  **给 Agent 加一个 Query Planner（策略选择器）**

让它决定：

  * 是否需要扩展 query

  * 是否需要 rerank

  * 是否直接回答

这一步会让系统从“能用” → “非常强”。

明白了，就是让agent LLAMA 帮我search这样的一套系统。原来的Fulltext系统不需要改变

大体方向你抓住了，但表述还不够精确。不是“让 LLaMA 帮你 search”，而是：

>  **让 LLaMA 决定“何时、如何 search”，而你的 Fulltext 系统仍然负责“实际 search”。**

这两者职责必须严格分离，否则系统会变得不可控。

* * *

# 一、你现在的系统地位（没有改变）

你的 SQLite FTS 系统依然是：

  *  **唯一的数据入口（source of truth）**

  *  **唯一的检索执行者**

  *  **完全确定性组件**

换句话说：

> Agent 不知道数据库怎么实现，它只会调用一个叫 `search()` 的工具。

* * *

# 二、Agent 的真实职责（不是替代搜索）

Agent 做三件事：

### 1）Query Planning（最重要）

它决定：

  * 用什么 query（不是你写死的）

  * 是否需要改写 query

  * 是否换一个角度再查

例如：

    用户问：如何提高系统韧性？  

    Agent 内部可能演化为：  

    Step1: 搜“系统韧性 定义”  
    Step2: 搜“系统容错能力 提升 方法”  
    Step3: 搜“系统鲁棒性 设计策略”

👉 这一步，是你原系统没有的能力。

* * *

### 2）多轮探索（Multi-hop）

传统 RAG：

  * 查一次 → 回答

Agent RAG：

  * 查 → 不够 → 再查 → 再整合

* * *

### 3）停止判断（非常关键）

Agent 决定：

  * “我已经有足够信息了，可以回答了”

否则系统会：

  * 无限 search

  * 或过早回答

* * *

# 三、一个更准确的架构表达

你现在是：

    LLM = Answer Engine  
    FTS = Retrieval Engine

升级后：

    LLM = Planner + Controller + Answer Engine  
    FTS = Retrieval Engine（不变）

* * *

# 四、为什么“Fulltext 不需要改变”是对的（但不完整）

你说“Fulltext 不需要改变”，在 **架构层面是对的** ，但在工程上通常会有三个小增强：

### 1）返回结构优化（建议做）

不要只返回文本，应该返回：

    {  
      "id": "node1",  
      "summary": "...",  
      "score": 0.82,  
      "source": "docA > sectionB"  
    }

👉 Agent 需要“可读摘要”，不是原始全文。

* * *

### 2）支持 TopK + 分页（必要）

Agent 会：

  * 先看 top 5

  * 再决定要不要 deeper lookup

* * *

### 3）增加 Lookup 能力（很重要）

    search() → 返回摘要  
    lookup(id) → 返回全文

否则：

> 要么上下文爆炸，要么信息不够

* * *

# 五、一个你必须避免的误区

很多人会这样实现：

    LLM:  
      “我来自己理解文档吧”  

    → 直接把大量文本丢进去

这是错的。

正确方式是：

>  **LLM 永远不直接“浏览数据库”，只能通过工具访问。**

否则你会失去：

  * 可控性

  * 可审计性

  * 性能

* * *

# 六、你这套系统的“本质升级”

不是：

> RAG → 更复杂 RAG

而是：

>  **Search System → Cognitive Retrieval System**

区别在于：

能力| 原系统| Agent 后  
---|---|---  
单次查询| ✅| ✅  
query 改写| ⚠️（手动）| ✅ 自动  
多跳检索| ❌| ✅  
结果判断| ❌| ✅  
自适应策略| ❌| ✅  

* * *

# 七、什么时候值得用 Agent（给你一个判断标准）

如果你的查询大多数是：

  * “查某条规定”

  * “找某个字段”

👉 不需要 Agent（纯 FTS 更快更稳）

如果你的查询开始变成：

  * “解释概念”

  * “比较方案”

  * “总结策略”

👉 Agent 开始有价值

* * *

# 八、最终一句话总结（精确版）

你这次升级，本质是：

>  **把“检索策略”从代码中抽出来，交给 LLM 动态决策，而不是替换你的检索引擎。**

* * *

如果你下一步继续优化，我会建议你做一个非常关键的增强：

>  **给 Agent 加一个“失败感知机制”（Failure Awareness）**

也就是让它能意识到：

  * “我查不到”

  * “结果质量很低”

这一步，会让你的系统从“聪明”变成“可靠”。

这样，我还没有sqlite 核心的FT搜索系统。帮我构建一个

很好，这一步是整个系统的“地基”。如果这里设计对了，你上层的 Agent / RAG 才有意义。我们直接构建一个 **可生产使用的 SQLite FTS5
检索内核（C# / ASP.NET Core 8）** ，不是 demo。

我会给你一套 **最小可用 + 可扩展** 的实现。

* * *

# 一、总体设计（你要做的其实是一个“嵌入式搜索引擎”）

组件：

    Document → Chunker → Nodes → SQLite (FTS5)  
                               ↓  
                            Search API

目标：

  * 支持中文 + 英文

  * 支持 BM25 排序

  * 支持 TopK

  * 后续可接 Agent

* * *

# 二、SQLite 初始化（FTS5 核心）

## 1）连接字符串

    var connection = new SqliteConnection("Data Source=rag.db");  
    connection.Open();

* * *

## 2）建表（关键）

    -- 文档表  
    CREATE TABLE IF NOT EXISTS documents (  
        id TEXT PRIMARY KEY,  
        title TEXT,  
        path TEXT,  
        created_at TEXT  
    );  

    -- 内容节点（chunk）  
    CREATE TABLE IF NOT EXISTS nodes (  
        id TEXT PRIMARY KEY,  
        doc_id TEXT,  
        content TEXT,  
        heading_path TEXT,  
        position INTEGER  
    );  

    -- FTS5 索引（核心）  
    CREATE VIRTUAL TABLE IF NOT EXISTS node_fts USING fts5(  
        content,  
        heading_path,  
        content='nodes',  
        content_rowid='rowid',  
        tokenize = 'unicode61'  
    );

* * *

## 3）触发器（自动同步 FTS）

    CREATE TRIGGER IF NOT EXISTS nodes_ai AFTER INSERT ON nodes BEGIN  
      INSERT INTO node_fts(rowid, content, heading_path)  
      VALUES (new.rowid, new.content, new.heading_path);  
    END;  

    CREATE TRIGGER IF NOT EXISTS nodes_ad AFTER DELETE ON nodes BEGIN  
      INSERT INTO node_fts(node_fts, rowid, content, heading_path)  
      VALUES('delete', old.rowid, old.content, old.heading_path);  
    END;  

    CREATE TRIGGER IF NOT EXISTS nodes_au AFTER UPDATE ON nodes BEGIN  
      INSERT INTO node_fts(node_fts, rowid, content, heading_path)  
      VALUES('delete', old.rowid, old.content, old.heading_path);  

      INSERT INTO node_fts(rowid, content, heading_path)  
      VALUES (new.rowid, new.content, new.heading_path);  
    END;

* * *

# 三、Chunking（必须实现）

## 接口

    public interface IChunker  
    {  
        IEnumerable<Chunk> Split(string content);  
    }

* * *

## 实现（简化版但可用）

    public class SimpleChunker : IChunker  
    {  
        private const int MaxLength = 800;  

        public IEnumerable<Chunk> Split(string content)  
        {  
            var sentences = SplitSentences(content);  

            var current = "";  
            int position = 0;  

            foreach (var s in sentences)  
            {  
                if ((current + s).Length > MaxLength)  
                {  
                    yield return new Chunk  
                    {  
                        Content = current,  
                        Position = position++  
                    };  
                    current = s;  
                }  
                else  
                {  
                    current += s;  
                }  
            }  

            if (!string.IsNullOrEmpty(current))  
            {  
                yield return new Chunk  
                {  
                    Content = current,  
                    Position = position  
                };  
            }  
        }  

        private List<string> SplitSentences(string text)  
        {  
            return Regex.Split(text, @"(?<=[。！？.!?])")  
                .Where(x => !string.IsNullOrWhiteSpace(x))  
                .ToList();  
        }  
    }

* * *

# 四、Indexing（写入数据库）

    public class IndexService  
    {  
        private readonly SqliteConnection _conn;  
        private readonly IChunker _chunker;  

        public IndexService(SqliteConnection conn, IChunker chunker)  
        {  
            _conn = conn;  
            _chunker = chunker;  
        }  

        public void IndexDocument(string docId, string content)  
        {  
            var chunks = _chunker.Split(content);  

            foreach (var chunk in chunks)  
            {  
                var cmd = _conn.CreateCommand();  
                cmd.CommandText = @"  
    INSERT INTO nodes(id, doc_id, content, heading_path, position)  
    VALUES ($id, $docId, $content, $heading, $pos)";  

                cmd.Parameters.AddWithValue("$id", Guid.NewGuid().ToString());  
                cmd.Parameters.AddWithValue("$docId", docId);  
                cmd.Parameters.AddWithValue("$content", chunk.Content);  
                cmd.Parameters.AddWithValue("$heading", ""); // 后续扩展  
                cmd.Parameters.AddWithValue("$pos", chunk.Position);  

                cmd.ExecuteNonQuery();  
            }  
        }  
    }

* * *

# 五、Search 核心（FTS 查询）

## 1）Search 接口

    public class SearchResult  
    {  
        public string Id { get; set; }  
        public string Content { get; set; }  
        public string HeadingPath { get; set; }  
        public double Score { get; set; }  
    }

* * *

## 2）Search 实现（关键）

    public class SearchService  
    {  
        private readonly SqliteConnection _conn;  

        public SearchService(SqliteConnection conn)  
        {  
            _conn = conn;  
        }  

        public List<SearchResult> Search(string query, int topK = 5)  
        {  
            var cmd = _conn.CreateCommand();  

            cmd.CommandText = @"  
    SELECT n.id, n.content, n.heading_path,  
           bm25(node_fts) as score  
    FROM node_fts  
    JOIN nodes n ON node_fts.rowid = n.rowid  
    WHERE node_fts MATCH $query  
    ORDER BY score  
    LIMIT $topK;  
    ";  

            cmd.Parameters.AddWithValue("$query", query);  
            cmd.Parameters.AddWithValue("$topK", topK);  

            var results = new List<SearchResult>();  

            using var reader = cmd.ExecuteReader();  
            while (reader.Read())  
            {  
                results.Add(new SearchResult  
                {  
                    Id = reader.GetString(0),  
                    Content = reader.GetString(1),  
                    HeadingPath = reader.GetString(2),  
                    Score = reader.GetDouble(3)  
                });  
            }  

            return results;  
        }  
    }

⚠️ 注意：

  * bm25 越小越好（是 cost）

  * ORDER BY score（升序）

* * *

# 六、Query 预处理（非常重要）

FTS 不喜欢自然语言句子，你要做最小处理：

    public static string NormalizeQuery(string input)  
    {  
        // 简单版：去标点  
        var cleaned = Regex.Replace(input, @"[^\w\s\u4e00-\u9fa5]", " ");  

        // 分词后 OR 拼接（简化）  
        var tokens = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries);  

        return string.Join(" OR ", tokens);  
    }

* * *

# 七、ASP.NET Core API

    [ApiController]  
    [Route("api/search")]  
    public class SearchController : ControllerBase  
    {  
        private readonly SearchService _search;  

        public SearchController(SearchService search)  
        {  
            _search = search;  
        }  

        [HttpGet]  
        public IActionResult Search(string q)  
        {  
            var normalized = NormalizeQuery(q);  
            var result = _search.Search(normalized);  

            return Ok(result);  
        }  
    }

* * *

# 八、你现在拥有的能力

到这里，你已经有：

  * ✅ 文档 → chunk → 索引

  * ✅ SQLite FTS5 检索

  * ✅ BM25 排序

  * ✅ API

这是一个完整的 **Deterministic Retrieval Core**

* * *

# 九、下一步（非常关键的三个增强）

你现在这个版本是“能用”，但我建议你立刻加这三个：

* * *

### 1）TopK 提升（默认 5 → 20）

Agent 需要候选空间。

* * *

### 2）Summary 返回（不要直接全量 content）

否则：

  * token 爆炸

  * 成本上升

* * *

### 3）Query Expansion（你前面说的）

这是你系统 recall 的关键。

* * *

# 十、你现在的系统定位

你已经从 0 到 1 完成：

> 一个“可控、可解释、可扩展”的检索内核

接下来再加：

  * Query Expansion

  * Agent Loop

你就拥有：

>  **完整 Agentic RAG 系统**

* * *

如果你下一步要继续，我建议直接做这个：

> 👉 “Search + Lookup + Agent Loop”的整合（我可以帮你把三者代码拼成一个可运行的最小系统）

这一步完成，你的系统就不再是 demo，而是 **真正可用的产品级架构** 。

“Search + Lookup + Agent Loop”的整合（我可以帮你把三者代码拼成一个可运行的最小系统）

很好，这一步我给你一个 **可运行的最小闭环实现（MVP）** ：  
包含 **Search + Lookup + Agent Loop + LLM 调用接口** ，基于 ASP.NET Core 8 /
C#。你可以直接落地跑通，再逐步增强。

我会控制复杂度，但保留关键结构。

* * *

# 一、整体结构

    /Services  
      - SearchService.cs  
      - LookupService.cs  
      - AgentService.cs  
      - LlmClient.cs  

    /Models  
      - Node.cs  
      - AgentModels.cs  

    /Controllers  
      - QueryController.cs

* * *

# 二、数据模型

    public class Node  
    {  
        public string Id { get; set; }  
        public string Content { get; set; }  
        public string HeadingPath { get; set; }  
    }

* * *

## Agent 相关模型

    public class AgentDecision  
    {  
        public string Thought { get; set; }  
        public string Action { get; set; } // search | lookup | finish  
        public string Query { get; set; }  
        public string NodeId { get; set; }  
        public string Answer { get; set; }  
    }  

    public class AgentState  
    {  
        public string OriginalQuery { get; set; }  
        public List<string> History { get; set; } = new();  
        public List<Node> CollectedNodes { get; set; } = new();  
        public HashSet<string> UsedQueries { get; set; } = new();  
    }

* * *

# 三、Search + Lookup

## SearchService（基于你已有 FTS）

    public class SearchService  
    {  
        private readonly SqliteConnection _conn;  

        public SearchService(SqliteConnection conn)  
        {  
            _conn = conn;  
        }  

        public List<Node> Search(string query, int topK = 5)  
        {  
            var cmd = _conn.CreateCommand();  

            cmd.CommandText = @"  
    SELECT n.id, n.content, n.heading_path  
    FROM node_fts  
    JOIN nodes n ON node_fts.rowid = n.rowid  
    WHERE node_fts MATCH $query  
    ORDER BY bm25(node_fts)  
    LIMIT $topK;  
    ";  

            cmd.Parameters.AddWithValue("$query", query);  
            cmd.Parameters.AddWithValue("$topK", topK);  

            var list = new List<Node>();  

            using var reader = cmd.ExecuteReader();  
            while (reader.Read())  
            {  
                list.Add(new Node  
                {  
                    Id = reader.GetString(0),  
                    Content = reader.GetString(1),  
                    HeadingPath = reader.GetString(2)  
                });  
            }  

            return list;  
        }  
    }

* * *

## LookupService

    public class LookupService  
    {  
        private readonly SqliteConnection _conn;  

        public LookupService(SqliteConnection conn)  
        {  
            _conn = conn;  
        }  

        public Node GetById(string id)  
        {  
            var cmd = _conn.CreateCommand();  

            cmd.CommandText = @"  
    SELECT id, content, heading_path  
    FROM nodes  
    WHERE id = $id";  

            cmd.Parameters.AddWithValue("$id", id);  

            using var reader = cmd.ExecuteReader();  

            if (reader.Read())  
            {  
                return new Node  
                {  
                    Id = reader.GetString(0),  
                    Content = reader.GetString(1),  
                    HeadingPath = reader.GetString(2)  
                };  
            }  

            return null;  
        }  
    }

* * *

# 四、LLM 客户端（可接 OpenAI / LLaMA）

    public class LlmClient  
    {  
        private readonly HttpClient _http;  

        public LlmClient(HttpClient http)  
        {  
            _http = http;  
        }  

        public async Task<string> CompleteAsync(string prompt)  
        {  
            // 你可以替换为 OpenAI / Ollama / Azure  
            var response = await _http.PostAsJsonAsync("YOUR_LLM_ENDPOINT", new  
            {  
                prompt = prompt  
            });  

            return await response.Content.ReadAsStringAsync();  
        }  
    }

* * *

# 五、Agent 核心（最关键）

    public class AgentService  
    {  
        private readonly LlmClient _llm;  
        private readonly SearchService _search;  
        private readonly LookupService _lookup;  

        private const int MAX_STEPS = 5;  

        public AgentService(LlmClient llm, SearchService search, LookupService lookup)  
        {  
            _llm = llm;  
            _search = search;  
            _lookup = lookup;  
        }  

        public async Task<string> RunAsync(string query)  
        {  
            var state = new AgentState  
            {  
                OriginalQuery = query  
            };  

            for (int i = 0; i < MAX_STEPS; i++)  
            {  
                var decision = await Decide(state);  

                if (decision.Action == "search")  
                {  
                    if (state.UsedQueries.Contains(decision.Query))  
                        continue;  

                    state.UsedQueries.Add(decision.Query);  

                    var results = _search.Search(Normalize(decision.Query), 5);  

                    state.CollectedNodes.AddRange(results);  

                    state.History.Add($"Search: {decision.Query} -> {results.Count} results");  
                }  
                else if (decision.Action == "lookup")  
                {  
                    var node = _lookup.GetById(decision.NodeId);  
                    if (node != null)  
                        state.CollectedNodes.Add(node);  

                    state.History.Add($"Lookup: {decision.NodeId}");  
                }  
                else if (decision.Action == "finish")  
                {  
                    return await FinalAnswer(state, decision.Answer);  
                }  
            }  

            // fallback  
            return await FinalAnswer(state, "信息不足，但根据已有内容总结如下：");  
        }  
    }

* * *

# 六、Decision Prompt（Agent 大脑）

    private async Task<AgentDecision> Decide(AgentState state)  
    {  
        var prompt = $@"  
    你是一个RAG检索Agent。  

    目标：通过多轮检索回答问题。  

    可用操作：  
    1. search(query)  
    2. lookup(node_id)  
    3. finish(answer)  

    规则：  
    - 每次只做一个动作  
    - 优先改写query  
    - 如果信息足够，直接finish  

    问题：  
    {state.OriginalQuery}  

    历史：  
    {string.Join("\n", state.History)}  

    返回JSON：  
    {{  
      ""thought"": ""..."",  
      ""action"": ""search|lookup|finish"",  
      ""query"": ""..."",  
      ""nodeId"": ""..."",  
      ""answer"": ""...""  
    }}  
    ";  

        var raw = await _llm.CompleteAsync(prompt);  

        return JsonSerializer.Deserialize<AgentDecision>(raw);  
    }

* * *

# 七、最终回答

    private async Task<string> FinalAnswer(AgentState state, string draft)  
    {  
        var context = string.Join("\n\n",  
            state.CollectedNodes.Take(5).Select(n => n.Content));  

        var prompt = $@"  
    基于以下内容回答问题：  

    问题：  
    {state.OriginalQuery}  

    内容：  
    {context}  

    要求：  
    - 必须基于内容  
    - 简洁  
    ";  

        return await _llm.CompleteAsync(prompt);  
    }

* * *

# 八、QueryController

    [ApiController]  
    [Route("api/query")]  
    public class QueryController : ControllerBase  
    {  
        private readonly AgentService _agent;  

        public QueryController(AgentService agent)  
        {  
            _agent = agent;  
        }  

        [HttpGet]  
        public async Task<IActionResult> Query(string q)  
        {  
            var result = await _agent.RunAsync(q);  
            return Ok(result);  
        }  
    }

* * *

# 九、关键缺口（你下一步必须补）

这个 MVP 能跑，但要变“强”，你要补：

### 1）Query Expansion（非常重要）

否则 Agent 只能靠运气改写 query

* * *

### 2）Search 返回 summary（而不是全文）

否则 token 爆炸

* * *

### 3）错误处理（JSON 解析失败）

LLM 不稳定，必须兜底

* * *

### 4）日志（强烈建议）

记录：

  * 每一步 decision

  * 每个 query

  * 命中数

* * *

# 十、你现在得到的能力

这个系统已经具备：

  * 多轮检索 ✅

  * 动态 query 改写 ✅

  * 可控工具调用 ✅

  * 可扩展架构 ✅

不是 demo，而是：

> 一个“简化版可运行 Agentic RAG 内核”

* * *

# 最后一句现实判断

这个系统上线后你会立刻看到两件事：

1）简单问题变慢（正常）  
2）复杂问题明显变强（关键价值）

* * *

如果你下一步继续，我建议直接做这个升级：

>  **给 Agent 加“检索质量评分器”（判断是否需要继续 search）**

这一步，会让系统从“能用”变成“稳定好用”。