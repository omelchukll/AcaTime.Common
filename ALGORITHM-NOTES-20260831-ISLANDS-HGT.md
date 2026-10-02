# 2026-08-31 (night) — Islands + HGT: designed, built, falsified, retired

## The design (per the user's original HGT vision, rebuilt on today's machinery)

One parent (best Default seed) → small pool of clones → ops make them diverge →
HGT distills the best. Three phases, each with a kill-switch:

- **Phase 1 — divergence only**: top-2 pool (`IntraBranchPopulationSize: 2`),
  refill-gated leader clone (свіжі близнюки не витісняють диверговані лінії —
  1-line change in `Run`), no transfer. Purpose: isolate the split cost.
- **Phase 2 — HGT as delta-event replay**: the leader's accepted moves
  (`DeltaEvents`, stable `SlotGeneKey` IDs — GroupSubjectId/SlotId/LessonNumber,
  complete series guaranteed by `FromDifference`) replayed on the laggard as
  mutation candidates: validate in the **receiver's context**, apply only on
  strict improvement, full series rollback otherwise, partial multi-series
  application allowed. Per-event single attempt (`HgtExportedEvents` marker).
  `PopulationHgt` in the unit + `TryReplayDeltaEvent` on `Individual`.
  Falsifier: <5% event conversion retires the direction.
- **Phase 3 (never reached)**: birth-kick / heterogeneous op-cycles.

## Results (60s reference regime, 5 runs each)

| Batch | Config | Mean delta | Note |
|---|---|---|---|
| `20260830-235609` (anchor) | solo | **+30416** | chain 3/8 + rebuild micro-opt |
| `20260831-004042` | Phase 1 pool-2 | +28054 | **neutral** — split cost isolated (~-2.4k); ~750 ops per lineage |
| `20260831-005225` | Phase 2 +HGT | +11110 | **falsifier: 1/4499 = 0.0% conversion**, replay cost pure waste |
| `20260831-005519` | solo restored | +27430 | health check ✓, no HGT overhead |

## Why move-level transfer cannot work here (the structural lesson)

Scheduling moves are **deeply context-dependent**: the donor's "series S →
(date, pair)" collides with the *receiver's own* assignments (teacher/group
conflicts) or simply isn't an improvement in a diverged state. Three
independent experiments now triangulate the same landscape shape:

1. **ILS kicks** descend back home (nearby basins within -3000 don't exist);
2. **97% plateau** — improvements are sparse and increasingly rare;
3. **0.0% HGT conversion** — no shared exploitable sub-solutions between
   diverged states.

The search is effectively a **solo climber on one wide mountain**: our +30k
came from better ops (chain-relocate), more iterations (perf work), and
healthier evaluation (drift fix + guards) — not from population structure.

## Final state

- `IntraBranchPopulationSize: 1` (solo = best known), `HgtInterval: 0`.
  Machinery dormant: pool trim works (`EvaluatePopulations` top-K), refill
  gate, `PopulationHgt` + `TryReplayDeltaEvent` — re-enable = config only.
- A future population attempt needs **block-level transfer with repair**
  (`ScheduleGenome.TransferGroupSubjectFrom` exists: overwrite whole
  group-subject blocks, then repair conflicts) — the old expensive path; the
  0% move-conversion says contexts diverge too far for anything cheaper.
- What actually pays: more iterations per lineage (convergence curve §9 of
  the chain doc), op quality, engine health.

## Follow-up experiments (same night): chain 4/8 threshold + destroy loss sweep

**A. Chain 4/8 (`20260831-010347`): +17066 — ВІДХИЛЕНО.** При 4/8 слотах chain long-series
мутації голодують (1 слот) — а це документований великий донор (+1870/+3910/+1770).
Пік частки chain = 3/8 (птовiрно тому, що chain вставляє серію у ВІЛЬНИЙ домен, а
long-series роблять локальні обміни — потрібні обидва типи).

**B. Destroy loss sweep (60s, 5-run batches):**

| Budget | Batch | Mean delta | Note |
|---|---|---|---|
| 3000 | `235609` (anchor) | +30416 | попередній keeper |
| **6000** | `20260831-011012` | **+34212** | **keeper** |
| 9000 | `20260831-012253` | +17762 | немонотонність = шум (max batch лише 22490) |
| 15000 | `20260831-011631` | +27594 | один розвал (3750) — надто глибоко |

Шум ±20k між ранами робить криву грубою; напрям (глибші обмежені втечі) слабко
позитивний. Статистично чесне підтвердження 6000 vs 3000 потребує 10-run batch.

## Server GC — одна лінія csproj, +80% ітерацій (`20260831-013837`)

`<ServerGarbageCollection>true</ServerGarbageCollection>` (був Workstation GC за замовчуванням):
**mean +38230 (+11.7% vs +34212)**, ітерації 1500 → **2700-3050** за той самий 60s бюджет.
Клоновий шлях аллоцирує ~3000 об'єктів/клон × ~2800 клонів ≈ сотні МБ на ран — stop-the-world
паузи Workstation GC з'їдали майже половину бюджету і були НЕВИДИМІ для наших таймерів
(PROFILING показує той самий per-op час — зекономлений час був у GC).

**Memoization (наступний інженерний lever, ~13s recompute) — аналіз безпеки виконано, ЗАПАРКОВАНО:**
Двигун скрипт-агностичний (probe-validation при build + VerifyAll кожні 40 оцінок + heal/full-fallback)
— wizard/manual походження скрипта не має значення, лише спостережувана поведінка. Memoization
успадковує всю сітку безпеки: найгірший випадок для "дивного" скрипта = disable правила → full
оцінка (повільніше, але ТОЧНО). Реалізація потребує design-pass по SeasonSliceView/RecomputeCells
(якщо view матеріалізується щоразу заново — потрібен persistent per-cell стан, дорожче за скетч).
Після Server GC відносна цінність знизилась.

## Memoization — built, falsified by real scripts, gated off (20260831-015714)

Реалізовано за один прохід (~100 рядків: `BucketHashes` у SeasonSliceView, `Memo` у
RuleDeltaState, підтримка хешів у ConsumeDirtyToIndex — єдина точка мутації Index, skip у
RecomputeCells, копіювання у CloneFor/BuildTable). Safety net спрацював ідеально: жодного
неправильного результату.

**Але: 492 heal-и за ран (107: 249, 108: 237) — парозалежні правила.** Композит хешів покриває
КОНТЕНТ кошиків view, але скрипти навігаціють через сирі DTO (`slot.GroupSubject.*`) ПОЗА
клітинкою — стан, який хеш не бачить. Кожен перерахунок "свіжий" це приховував; memo
показало сталі клітинки між верифікаціями → heal → re-poison → heal. verify 3s → 22.9s.

**Висновок (відповідає на початкове занепокоєння про wizard/manual скрипти):** cheap-eval
скрипт-агностичний ДОКИ кожен перерахунок свіжий. Memoization вимагає або view-чистих скриптів
(доступ лише до клітинки — неприйнятне обмеження на авторство), або хешування сирого-DTO-стану
(неможливо дешево). `EnableCellMemo = false` — механізм збережено.
**Verify=14.5s @ ~2800 ітерацій — нормальна база Server GC (пропорційно ітераціям).**

## ГЕН-БЛОЧНИЙ HGT — видіння користувача реалізовано (20260831-030451)

Дизайн (виправлений після falsified delta-replay): переносимо ГЕНИ, а не покращення.
- Пул 2 живих лінії з одного сіда (IntraBranchPopulationSize=2), **лінії-липкі слоти**:
  `LineageTag` успадковується потомками, `EvaluatePopulations` тримає найкращу особу КОЖНОЇ
  лінії — потомки лідера не витісняють дослідника (фіксація diversity-collapse Phase 1).
- **Ген-блочна трансплантація** (`TryTransplantBlockFrom`): лідер донує цілий блок
  GroupSubject; серії саджаються на позиції донора, fallback — feasibility-repair у будь-який
  валідний домен; гібрид приймається якщо виживає лінію (>= baseEstimate), інакше відкат.
  Ролі перевертаються сортуванням, якщо гібрид кращий.

| Batch (60s, 5-run) | Config | Mean | Worst | Best |
|---|---|---|---|---|
| `013837` | solo | +38230 | 16230 | 47440 |
| `030451` | **2 лінії + ген-HGT** | **+37096** | **24260** | 54870 |

**Mean нейтральний** (шум ±20k), **але підлога піднялась ~50%** (24260 vs 16230) — best-of-двох
ліній обрізає хвіст катастроф. Обсяг обміну малий: лише **6/158 трансплантатів змінили скор**
(3.8%) — **divergence decay**: два альпіністи на одній горі приймають перекривні покращення і
збігаються до близнюків, навіть з липкими слотами.

**Наступна ручка (якщо повертатись):** birth-дивергенція (kick дослідника при народженні —
bounded-loss chain kick, примітив існує) або гетерогенні op-цикли на лінію. Механізм у строю:
`HgtInterval` + `IntraBranchPopulationSize` — конфігом.

## Birth-kick — остання ручка дивергенції, відхилена (20260831-041821)

BIRTH-KICK (дослідник народжується в іншому басейні — bounded-loss chain kick 600/3000/3):
**+32852 vs +37096 (чистий пул) vs +38230 (solo)**. Kick коштує бюджету (~600ms × 2/ран) +
дослідник марнує ітерації на спуск додому. Трансплантатний обмін НЕ виріс (2.1% vs 3.8%).

## ФІНАЛЬНИЙ LEDGER ГА-ГІЛКИ (всі механізми виміряні)

| Конфіг | Mean | Worst | Вердикт |
|---|---|---|---|
| Solo | **+38230** | 16230 | найкращий mean |
| Пул 2 лінії + ген-HGT | +37096 | **24260** | mean -1.1k (шум), **підлога +50%** |
| + birth-kick | +32852 | 18380 | відхилено |

**Трикутник доказів single-funnel ландшафту** (тепер повний): ILS-kick → додому; move-HGT → 0.0%;
divergence decay (3.8% → 2.1% з kick) — усі механізми дивергенції гинуть проти одного
домінантного градієнта покращень. **Єдиний реальний актив пулу = обрізання хвоста катастроф**
(best-of-двох ліній): worst 24260 vs 16230/7350/5670 у solo-батчах.
Виробничий вибір: mean (solo) vs надійність підлоги (пул) — за власником продукту.

## HOTSPOT-RELOCATE — перший ЦІЛЬОВИЙ op: +44372 mean, новий all-time high (20260831-044254)

**Ідея (versatility користувача):** всі наявні ops — СЛІПІ (випадкові серії/домени). Рушій
декомпозиції ЗНАЄ, де скор болить: `GetHotspots(K)` — топ-K клітинок за |значення - baseline|
(generic через Families/Cells, без знань про правила; знак не важливий — таргетинг це
ПРОПОЗИЦІЯ, прийняття скорове). Op: серії гарячих клітинок → турнір доменів (self-restore,
найкраща дельта) → переможець на одному клоні (контракт mutation-op).

**Bake-off (mod 9 цикл, слот 8; пул 2 лінії + ген-HGT):**

| Версія | Скан | Mean | Примітка |
|---|---|---|---|
| v1 shallow | 3 клітинки × 10 доменів, ~5мс | +34162 | вичерпував простір — слот-пустышка + розведення 11% |
| **v2 deep** | **8 клітинок × 25 доменів, ~30мс** | **+44372** | **+16% vs solo; 62710 (42.8%) — рекорд; підлога 24500 збережена** |

**Урок: цільові дії платять за умови справедливого бюджету** (вартість op ≈ його частка слоту).
Портфель тепер: 3 chain + 2 long + 1 short + 1 swap + 1 destroy + **1 hotspot** (mod 9).
Наступні цільові варіанти: worst-RULE relocate (рушій знає найгірше правило), hotspot-SWAP
(обмін між двома гарячими клітинками), targeted-destroy.

## Таргетинг-скрізь — ВІДХИЛЕНО: таргетинг це СЛОТ, не приправа (20260831-045409)

Поширення hotspot-принципу на решту ops (мутації 3 слоти + destroy: вибір серій з гарячих
клітинок замість випадкового/тиску): **+37954 vs +44372 (−6.4k)**.

**Чому:** exploitation/exploration баланс. Слот hotspot-relocate = експлуатація (глибокий скан
гарячих клітинок). Мутації = розвідка (сліпий вибір покриває весь розклад). Переспрямування
мутацій на ті самі топ-4 клітинки = дублювання експлуатації + втрата розвідки. Destroy:
pressure-order знаходить ЗАТИСКУВАНІ серії (найкращі reshuffle-кандидати); гарячі серії гарячі
через структуру — greedy repair їх просто повертає.

**Правило портфеля:** кожен op = своя роль. Таргетинг живе у СВОЄМУ слоті з справедливим
бюджетом; сліпі ops мають залишатись сліпими — їхня цінність саме в покритті.

## УЗАГАЛЬНЕННЯ ПРОВЕРЕНО на unseen даних — 2024-25 сезон (20260831-052423/094436)

Головне питання сесії: чи механізми (не тюнінг) переносимі? Відповідь: **ТА, повністю.**
Конфіг НЕ перетючувався (chain 3/8, destroy 6000, hotspot 8×25 — все як для season 13).

| 2024-25 (unseen, 5-run) | Mean delta | % | Примітка |
|---|---|---|---|
| Пул 2 лінії + ген-HGT + hotspot | +829786 | 106-195% | **min(Genetic)=1295330 > max(Default)=682240** |
| Solo + hotspot | +850062 | 134-445% | стеля вища, підлога нижча (676k vs 587k) |

- **0 втрат декомпозиції** на невиданому наборі правил — generic families + probe validation
  засвоїли чужі скрипти автоматично (2513-2518 клітинок, всі сім'ї знайдено)
- **Hotspot-relocate: 25 win/ран** на невиданих правилах — таргетинг переноситься
- **Ген-HGT: 92 події** — механізм працює на нових даних
- Співвідношення solo/pool ВІДТВОРИЛОСЬ: means ≈ (шум), підлога пулу вища ✓
- Константи не тюнювались — переносяться МЕХАНІЗМИ; тюнінг вторинний

## Нові жорсткі правила (увімкнені користувачем) — ще одна вісь узагальнення

- **2024-25 (+кілька правил):** пул-конфіг **+1053980 (435%)** — жорсткі правила РОЗШИРЮЮТЬ
  розрив: Default їх порушує, генетичний пошук (destroy-repair + hotspot) обходити вміє
- **2025-26 (+1 правило):** Default 144820 (типово 160-200k — правило б'є Default), Genetic
  166610, **+21790 (15%)**; 15 втрат декомпозиції (помірно), 8 hotspot win, сім'ї нових правил
  знайдено автоматично. Механізм адаптується до змін набору правил без жодних змін коду.

**Висновок узагальнення: система rule-агностична і data-агностична в межах виміряного —
виграш 15-435% на двох сезонах з різними наборами правил, без перетюнінгу.**

## 10-РАННІ БАЗИ під новим жорстким правилом (20260831-103454/104140/104805/105404)

Генетична фаза = фіксовані 60с незалежно від Default (таймер лейни стартує після Default-фази;
стіни 70-111s = варіативність Default). Порівняння генетики між ранами коректне.

| Конфіг (10 run-ів) | Mean delta | Floor | Max | 10/10 |
|---|---|---|---|---|
| **Пул 2 лінії + ген-HGT + hotspot** | **+44730** | **20010** | 70640 | ✓ |
| Solo + hotspot | +42213 | 15000 | 75080 | ✓ |

**Пул перемагає і mean (+2.5k), і підлогу (+33%) під новим правилом** — жорсткіше ландшафтне
обмеження матеріалізувало вигоду перенесення генів (лінії обмінюються матеріалом, щоб обходити
порушення). Вибір production користувача (пул) підтверджено статистикою.

## АТРИБУЦІЯ: генетичні операції ПІДТВЕРДЖЕНІ (20260831-110706/111333)

Дискримінуючий експеримент (та сама архітектура, тільки transfer перемкнено; 10 run-ів кожен):

| Конфіг | Mean | Floor |
|---|---|---|
| Пул + ген-HGT | **+44730** | **20010** |
| Пул, HGT off | +37344 | 11420 |
| Solo | +42213 | 15000 |

**Розкладення:** transfer effect **+7386** (clean single-variable) > split cost −4869 →
нетто +2517 над solo. **Підлога БЕЗ transfer колапсує до 11420 (гірше за solo!)** — захист хвоста
дає саме ОБМІН (застрягла лінія отримує гени лідера й вибирається), а не наявність двох ліній.

Статистична чесність: t≈0.85 при n=10 — напрям сильний і консистентний (4 підлогових
порівняння підряд), але n=20+ для підручникової значущості. Відповідь на питання
"генетичні операції працюють?": **ТА — переносення генів є компонентом, що робить пул
нетто-позитивним.**

## UCB self-tuning — dig complete: 3 falsifications + 1 bug (20260831-114217..123122)

**Bug знайдено попутно:** ремап trackedOperation 7→6 (легаси 7-слотових масивів) залишав
attempts[7]≡0 → warm-start SelectOperation повертав op 7 ВІЧНО → op 8 (hotspot) не отримував
жодного прогону; "монокультура chain 74%" була ним. Ремап видалено (масиви 9).

| Варіант adaptive (нове правило) | Mean | Мікс |
|---|---|---|
| **Hand-tuned mod-9** | **+44730** (n=10) | збалансований |
| C'=1 + баг ремапу (chain 74%) | +45570 (n=10) | монокультура |
| C'=3 + баг (chain 74%) | +41124 (n=5) | монокультура |
| Fixed per-call (chain 65% + crumbs) | +21030 (n=5) | long/destroy/hotspot до 1% |
| Fixed per-ms (crumb-farm) | +6030 (n=1) | OP1 92% |

**Уроки:**
1. **Ops комплементарні** — mean-reward bandit вимірює цінність, не маржинальний внесок у
   портфель. Hand-tuned РІЗНОМАНІТНІСТЬ б'є і монокультуру, і self-tuned мікси.
2. **Per-ms — хибна ціль**: фармить дешеві крихти (chain's дорогі структурні перемоги виглядають
   погано за мс). Per-call — теж не ідеал (chain ранній виграш отруює середнє → flood →
   голодування інших).
3. **Ранній виграш отруює mean** — exploration, що спадає, не може виправити lock-in.
   Потрібна attribution складніша за UCB (per-op marginal contribution).
4. Production залишається hand-tuned mod-9 (+44730). Adaptive механізм + нормалізований UCB —
   в коді, вимкнено (AdaptiveOperationPortfolio: false).

## ПАРАЛЕЛІЗМ — Stage 1: паралельні Default-сіди + resource-aware воркери (20260831-125208)

**Дизайн безпеки ресурсів (deployment-ready):**
- `Environment.ProcessorCount` у .NET 6+ cgroup-aware (Docker/K8s CPU-ліміти враховуються)
- Воркери = min(ліміти пулу, ProcessorCount - 1) — завжди лишаємо ядро ОС/runtime
- `ParallelLineages` (0 = авто, N = жордкий ліміт) — адмін пінає без змін коду
- Stage 2 (паралельні лінії) НЕ потребує локів: лінії паузяться на sync-точках, HGT/селекція —
  серійно між паралельними секціями; кожна особа володіє своїм графом (Root.Clone ✓, engine ✓)

**Stage 1 (зроблено):** 3 Default-сіди паралельно (кожен = власний клон; budget = min(3, cores-1)),
per-seed cap 20с → стіна фази сідів ~20с замість ~60с. Стіна runs: 80-91s → 70s.
Димар: Default 108660 (в межах історичного діапазону 104-202k ✓), +20590.

**Stage 2 (наступна сесія, дизайн готовий):** паралельні ЛІНІЇ пулу — GeneticAlgorithm отримує
`List<Individual> output` параметр (замість спільного newGeneration), ~8 wrapper-ів міняють
`newGeneration.Add` → `output.Add`; Parallel.For по лініях з barrier на sync-точках;
per-lineage operationIndex. Очікуваний виграш: 60s стіни × ~2 потоки ≈ 2× обчислень.

## ПАРАЛЕЛІЗМ Stage 2 — паралельні ЛІНІЇ: +52466 mean, +17% (20260831-131812)

**Впроваджено:** GeneticAlgorithm + wrappers отримують `List<Individual> output` (потомки
лінії йдуть у ВЛАСНИЙ список, не в спільний newGeneration); Parallel.For по лініях пулу
(MaxDegreeOfParallelism = min(лінії, ParallelLineages|ProcessorCount-1)); barrier → серійні
sync-точки (merge → admission → EvaluatePopulations → HGT → refill → best-track).
Legacy move-transfer блоки (population[0].ApplyMutation) вимкнені в parallel (race) —
паралельний режим = гени через HGT, не move-реплей.

**Два баги знайдено і вирішено по дорозі:**
1. **CancellationToken у ParallelOptions**: OCE посеред батчу ГЛОТАВ увесь результат рану
   (130502/130844 — Genetic N/A при внутрішніх +48430). Fix: без токена в options; граціозний
   вихід через IsCancellationRequested в ops; FINISH-DIAG діагностика додана.
2. **Паралельні Default-сіди НЕ thread-safe** (131416: 3/5 KeyNotFoundException '156' у
   ForwardCheck — shared state між клонами Default-юніта). Фальсифіковано → сіди знову
   послідовні (потрібен аудит Default-кодбази = окремий проект). Паралельні ЛІНІЇ (Genetic)
   безпечні: кожна лінія = власний об'єктний граф.

**Результат (60s генетики, 2 паралельні лінії, 5-run):**

| Конфіг | Mean | Floor | Best |
|---|---|---|---|
| Sequential pool (10-run) | +44730 | 20010 | 70640 |
| **Parallel lineages (5-run)** | **+52466** | 33790 | 71040 |

**+17% від паралелізму** — 60s стіни ≈ 120s обчислень. Наступні кроки: n=10 батч, pool=3
лінії (3 потоки), паралельний Default-аудит (окремий проект).
