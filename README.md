# Pawnshop · 典当行当票业务服务（C# / .NET 11）

面向典当行的**当票核心业务服务**：客户以金饰、名表质押或以房产证抵押取得当金；
覆盖收当开票、费用计算、续当（先结清本期综合费）、全额/部分赎当（剩余当物重开当票、
金饰按当天金价与成色重估）、逾期宽限→绝当认定、绝当物公开拍卖/变卖与余款退还的完整闭环。

费率、期限、宽限、绝当处置阈值等规则严格映射《典当管理办法》
（商务部、公安部 2005 年第 8 号令），并以可执行测试锁定口径。

## 一、业务规则与法规映射

| 业务规则 | 系统实现 | 法规依据 |
|---|---|---|
| 当期最长 6 个月；续当一次最长 6 个月，续当期自原届满日起算 | `PawnRegulation.MaxTermMonths/MaxRenewalMonths`；`BillingPeriod` 追加账期时 `StartDate = 上期 DueDate` | 第三十二条、第三十九条 |
| 动产质押（金饰、名表）月综合费率 ≤ 当金 **42‰** | `PawnRegulation.MaxMonthlyComprehensiveRateMovable = 0.042`，`PawnItem.SetLoanTerms` 强制校验，超限抛 `FEE_RATE_EXCEEDS_CAP` | 第三十八条 |
| 房地产抵押（房产证）月综合费率 ≤ **27‰** | `...RealEstate = 0.027`，按当物类别分别适用 | 第三十八条 |
| 财产权利质押月综合费率 ≤ 24‰（预留类别） | `...PropertyRight = 0.024` | 第三十八条 |
| 当期不足 5 日按 5 日收费 | `FeeCalculator` 提前结算时 `chargeDays = Max(实际天数, 5)` | 第三十八条 |
| 当金利率按央行 6 个月期法定贷款利率折算；**利息不得预扣** | 默认年利率 4.35%；出票时当金全额入账，放款不扣息，费用在续当/赎当时结算 | 第三十七条 |
| 续当前必须结清前期利息和当期费用 | `PawnTicketService.RenewAsync` 计算本期应结费用，`PaidAmount < FeeTotal` 即抛 `RENEWAL_FEE_NOT_SETTLED`，票状态不变 | 第三十九条 |
| 届满后 5 日宽限；逾期不赎不续为绝当；宽限期内赎当补收逾期罚息 | `GraceEndDate = DueDate + 5`；`SweepDeadPledgesAsync` 批处理；罚息按约定利率上浮 50%（30%–50% 区间取上限）按日计 | 第四十条 |
| 绝当物估价 ≥ **3 万元**必须公开拍卖/公开变卖；收入扣除处置费用及当金本息后**余款退还当户**，不足可追索 | `ProceedsWaterfall` 清算瀑布；`ProceedsWaterfall.EnsureMethodAllowed` 禁止大额自行处置；自动生成 `CustomerSurplusRefund` / `DeficiencyClaim` | 第四十三条(一) |
| 估价 < 3 万元可自行变卖/折价，损溢自负 | `DisposalMethod.SelfDisposal` 且估价不足阈值时允许，瀑布标记 `ShopBearsProfitOrLoss`，不退款不追索 | 第四十三条(二) |
| 金饰按当天金价和成色重估 | `ValuationService.ValueGold = 重量(g) × 当日足金金价(元/g) × 成色系数`（足金999=0.999、18K=0.75、14K=0.585），全部快照留痕 | 当票须载明成色/估价（第三十条） |
| 部分赎当后剩余当物重开当票 | `PartialRedeemAsync` 关闭旧票（`PartiallyRedeemed`），剩余当物重估、克隆并经 LTV 复核后开具新票，`ReopenedFromTicketNo` 留痕 | 业务要求 |
| 行内质押率（LTV）风控 | 金饰 80%、名表 55%、房产 70%（`PawnRegulation.LoanToValueRatio`，可按行内制度调整） | 本行风控政策 |

## 二、解决方案结构

```
Pawnshop.slnx
├── src/
│   ├── Pawnshop.Domain/          # 领域层：实体/值对象/领域服务/法规政策（零外部依赖）
│   │   ├── Customers/Customer.cs
│   │   ├── Tickets/              # PawnTicket(聚合根)、PawnItem、BillingPeriod、PaymentRecord、FeeBreakdown、状态枚举
│   │   ├── Billing/FeeCalculator.cs        # 费用/利息/罚息计算（纯函数式领域服务）
│   │   ├── Pricing/              # IGoldPriceProvider、GoldPriceQuote、ValuationService（金价×成色重估）
│   │   ├── Sales/DeadPledgeDisposal.cs     # 处置方式、清算瀑布、余款退款单
│   │   ├── Policy/PawnRegulation.cs        # 《典当管理办法》数值规则单一事实源
│   │   └── Exceptions/           # BusinessRuleException(带 ErrorCode)、EntityNotFoundException
│   ├── Pawnshop.Application/      # 应用层：用例编排、命令/结果 DTO、仓储/时钟/号段端口
│   │   ├── PawnTicketService.cs  # 收当/续当/赎当/部分赎当/绝当扫描/处置/退款全部用例
│   │   ├── Commands/Commands.cs
│   │   ├── Results/OperationResults.cs
│   │   └── Abstractions/         # IPawnTicketRepository、ICustomerRepository、IClock、ITicketNoGenerator
│   ├── Pawnshop.Infrastructure/  # 适配器：内存仓储、内存金价源、系统时钟、票号生成器、DI 装配
│   └── Pawnshop.Api/             # ASP.NET Core 最小 API 宿主 + 业务异常→HTTP 映射中间件
├── src/Pawnshop.Demo/            # 控制台端到端剧本（四条链路 + 真实金额输出）
└── tests/Pawnshop.Tests/         # xUnit：50 个领域/用例测试 + 4 个 WebApplicationFactory API 集成测试
```

依赖方向：`Api/Demo → Infrastructure → Application → Domain`；领域层不依赖任何框架。
仓储、金价源、时钟、票号均为端口接口，替换为 EF Core / 行情适配器 / 数据库号段即可落地生产。

## 三、当票状态机

```
                 收当 Open
                    │
                    ▼
                ┌────────┐  续当(结清本期费用, 追加账期)   ┌────────┐
                │ Active │ ───────────────────────────▶ │ Active │（RenewalCount++）
                └───┬────┘                                └───┬────┘
        全额赎当     │  部分赎当(选件赎回)                     │
        ┌───────────┼──────────────────┐                     │
        ▼           ▼                   ▼                     │
  ┌──────────┐ ┌────────────────┐  (剩余当物重开新票 Active)  │ 宽限届满未办
  │ Redeemed │ │PartiallyRedeemed│                            │
  └──────────┘ └────────────────┘                             ▼
                                                        ┌──────────────┐
                                          日终扫描/手工认定 │ DeadPledged   │
                                                        └──────┬───────┘
                                            公开拍卖/变卖/自行处置
                                                               ▼
                                                        ┌──────────────┐
                                                        │  Disposed     │
                                                        └──────────────┘
```

- 宽限期：`DueDate` 后 5 个自然日（含第 5 日）内仍可续当/赎当；次日扫描即认定绝当。
- 绝当处置后票终态 `Disposed`；公开处置产生的余款退款单可单独标记支付。

## 四、费用口径与算例

- **完整账期**（结算日 ≥ 届满日）：
  - 综合费 = Σ 当物分摊当金 × 该物约定月费率 × 账期月数（混押按件适用不同上限）
  - 利息 = 当金总额 × 约定年利率 × 月数 / 12
- **当期内提前结算**：按实际经过天数折算，`天数 = Max(实际天数, 5)`；
  综合费按 `/30` 折算日费率，利息按 `/365` 实际天数。
- **宽限期逾期罚息** = 当金 × 年利率 × 1.5 / 365 × 逾期天数。
- 金额一律 `decimal` 且 `AwayFromZero` 保留两位。

算例（测试与 Demo 中可复现）：

1. **续当闸门**：金饰票当金 100,000、月费率 42‰、年利率 4.35%、1 个月，到期续当
   → 综合费 4,200.00 + 利息 362.50 = **应结 4,562.50**；付 0 或差 1 分均被拒。
   若在届满后第 3 天（宽限内）续当，加罚息 53.63，应结 4,616.13；新账期仍自原届满日起算。
2. **绝当余款**：房产票当金 1,200,000、估价 1,800,000、月费率 27‰；
   2027-01-09 绝当，01-20 公开拍卖成交 1,900,000、费用 45,000；
   债权（本金+综合费 32,400+利息 4,350+17 天罚息 3,646.85）= 1,240,396.85；
   净收入 1,855,000 → **退还客户 614,603.15**。
3. **部分赎当重估**：80g 足金999 项链（收当日金价 780 → 估价 62,337.60，分摊 45,000）
   + 10g 18K 戒指（成色 0.75 → 5,850，分摊 4,000）；
   2027-01-05（金价 820、宽限第 2 天）赎回戒指：
   应付 = 本期费用 2,253.15（综合费 2,058 + 利息 177.63 + 罚息 17.52）+ 戒指本金 4,000 = **6,253.15**；
   项链重估 = 80 × 820 × 0.999 = **65,534.40**，据此重开 3 个月新票，剩余当金 45,000 沿用。
   若金价暴跌致重估价值 × LTV 低于剩余分摊，服务抛 `REVALUATION_LTV_EXCEEDED` 要求补差额后再开票。

## 五、快速开始

环境：.NET SDK 11（`dotnet --version` 可见 11.0.x）。

```bash
# 编译整个解决方案（0 警告 0 错误）
dotnet build Pawnshop.slnx

# 运行全部测试（54 个）
dotnet test Pawnshop.slnx

# 运行端到端剧本（四条链路，控制台打印完整单据与金额）
dotnet run --project src/Pawnshop.Demo

# 启动 API（默认 http://127.0.0.1:5188 可自行 --urls 指定）
dotnet run --project src/Pawnshop.Api --urls http://127.0.0.1:5188
```

API 启动时内置种子：当户 `C0001`（演示当户·张老板）与 2026-12-03 / 2027-01-05 / 2027-01-20 金价。

### API 一览

| 方法 | 路径 | 说明 |
|---|---|---|
| GET | `/api/health` | 健康检查 |
| GET | `/api/gold-price?date=yyyy-MM-dd` | 当日足金金价 |
| POST | `/api/customers` | 登记当户 |
| GET | `/api/customers` | 当户列表 |
| POST | `/api/tickets` | 收当开票（body 为 `CreatePawnTicketCommand`，枚举可用字符串） |
| GET | `/api/tickets?status=Active` | 当票列表（可按状态过滤） |
| GET | `/api/tickets/{ticketNo}` | 当票详情（含当物/账期/收款/处置） |
| GET | `/api/tickets/{ticketNo}/quote?date=` | 试算本期费用 |
| POST | `/api/tickets/{ticketNo}/renew` | 续当 `{renewMonths, paidAmount, today?}` |
| POST | `/api/tickets/{ticketNo}/redeem` | 全额赎当 `{paidAmount, today?}` |
| POST | `/api/tickets/{ticketNo}/partial-redeem` | 部分赎当+重开 `{redeemItemIds, newTermMonths, paidAmount, today?, appraiserValues?}` |
| POST | `/api/tickets/sweep-dead` | 日终批量绝当扫描 `{today?}` |
| POST | `/api/tickets/{ticketNo}/declare-dead` | 手工认定绝当 |
| POST | `/api/tickets/{ticketNo}/dispose` | 绝当处置 `{method: PublicAuction/PublicSale/SelfDisposal, salePrice, disposalCosts, disposalDate?, revalueGoldBeforeDisposal}` |
| POST | `/api/tickets/{ticketNo}/surplus-refund` | 支付应退余款 |

错误响应统一为 `400/404` + `{ errorCode, message, details }`，例如续当未结清：

```bash
curl -X POST http://127.0.0.1:5188/api/tickets/API-001/renew \
  -H 'Content-Type: application/json' \
  -d '{"renewMonths":1,"paidAmount":0,"today":"2027-01-03"}'
# HTTP 400
# {"errorCode":"RENEWAL_FEE_NOT_SETTLED",
#  "message":"续当被拒绝：续当前必须结清本期综合费及利息。本次应结费用 1368.75 元 ...",
#  "details":{"due":1368.75,"paid":0,"shortfall":1368.75,...}}
```

收当示例（金饰，金价值可留空由当日金价计算，也可逐件指定当金分摊或给总额按 LTV 自动分摊）：

```bash
curl -X POST http://127.0.0.1:5188/api/tickets \
  -H 'Content-Type: application/json' \
  -d '{
    "customerId":"C0001",
    "items":[
      {"kind":"GoldJewelry","name":"足金999项链","weightGrams":100,"purity":0.999,
       "principalShare":60000,"monthlyComprehensiveRate":0.042},
      {"kind":"LuxuryWatch","name":"劳力士","appraisedValue":180000,
       "principalShare":90000,"monthlyComprehensiveRate":0.038}
    ],
    "termMonths":1,"issueDate":"2026-12-03","ticketNo":"DP20261203-0001"
  }'
```

## 六、测试覆盖（54 个，全部通过）

- `FeePolicyTests`：42‰/27‰/24‰ 上限、超限拒绝、6 个月期限。
- `GoldValuationTests`：金价×成色公式、收当估价、跨日重估与历史留痕、非法成色。
- `CreateTicketTests`：混押出票、全额放款不预扣息、期限/费率/LTV 校验、按可贷额分摊、未知客户。
- `RenewalTests`：**未付费闸门**（含差 1 分）、足额续当后账期自旧届满日起算、宽限罚息、
  宽限末日/次日边界、期内按日折算与 5 日下限、超 6 月拒绝、已赎票拒绝续当。
- `RedemptionTests`：到期全额赎、当日赎按 5 日计费、宽限罚息、超宽限拒绝、付款不足。
- `DeadPledgeTests`：扫描边界（宽限当日仍 Active、次日绝当）、幂等、手工认定守卫、绝当后禁止赎续。
- `DeadPledgeDisposalTests`：大额禁止自行处置、公开拍卖余款 614,603.15 退还与退款单支付、
  低价不足形成追索 160,396.85、小额自行处置损溢自负、处置前金价重估改变阈值判定。
- `PartialRedemptionTests`：**部分赎当→旧票关闭→剩余金饰按新金价重估→新票条款/账期/留痕全断言**、
  付款不足不落库、金价崩盘 LTV 守卫、超宽限/全赎误用拒绝、名表评估价覆盖重估。
- `ApiEndpointTests`：真实 HTTP 管道下的健康检查、续当闸门、绝当公开处置余款、404 映射。

## 七、生产化扩展点

1. **持久化**：实现 `IPawnTicketRepository`/`ICustomerRepository` 的 EF Core（或 Dapper）版本；
   当票聚合的 `Periods/Items/Payments/Disposal` 按表映射，`UpdateAsync` 内做保存与乐观并发。
2. **真实金价**：实现 `IGoldPriceProvider` 对接上海黄金交易所/Au9999 行情或品牌金店报价，
   增加每日定时落库；`ValuationService` 无需改动。
3. **号段**：`ITicketNoGenerator` 替换为数据库序列/号段服务，保证多实例唯一。
4. **资金与合规**：接入支付/转账流水、退款审批；客户证件号加密与日志脱敏；
   房产证抵押需对接不动产抵押登记；绝当拍卖对接拍卖行委托与拍卖结果回填；
   收当环节补充赃物/禁收物品核验（《办法》第二十七条）与公安联网报备。
5. **批处理**：`SweepDeadPledgesAsync` 可由 Hangfire/定时任务每日执行；
   费用试算端点可对接当票打印（当票必备载明事项见第三十条，领域模型已含全部字段）。
6. **多租户/门店**：在 `PawnTicket` 与仓储查询中加入门店/机构维度与权限过滤。
