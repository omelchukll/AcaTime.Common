using System.Globalization;

namespace AcaTime.Algorithm.Genetic.Models
{
    /// <summary>
    /// Параметри алгоритму
    /// </summary>
    public class AlgorithmParams
    {
        /// <summary>
        /// Кількість результатів, які потрібно знайти
        /// </summary>
        public int ResultsCount { get; set; }

        /// <summary>
        /// Максимальна кількість ітерацій
        /// </summary>
        public int MaxIterations { get; set; }

        /// <summary>
        /// Максимальний час роботи алгоритму в секундах
        /// </summary>
        public int TimeoutInSeconds { get; set; }

        /// <summary>
        /// Кількість кращих слотів для вибору
        /// </summary>
        public int SlotsTopK { get; set; }

        /// <summary>
        /// Кількість кращих доменів для вибору
        /// </summary>
        public int DomainsTopK { get; set; }


        /// <summary>
        /// Температура для вибору слотів
        /// </summary>
        public double SlotsTemperature { get; set; }


        /// <summary>
        /// Температура для вибору доменів
        /// </summary>
        public double DomainsTemperature { get; set; }

        /// <summary>
        /// Шлях до зовнішнього (зовнішньо знайденого) допустимого розкладу.
        /// Якщо задано, юніт стартує з нього замість конструктивного DFS
        /// (домени слотів НЕ звужуються: оператори далі можуть перепризначати слоти).
        /// </summary>
        public string SeedSchedule { get; set; }

        /// <summary>Діагностика скану мутацій (тимчасово).</summary>
        public bool MutationDiagnostics { get; set; }

        /// <summary>
        /// Кількість додаткових ITC-операторів (0 = вимкнено; 1 = op9; 2 = op9+op10).
        /// Старі оператори та їх цикл не змінюються при 0.
        /// </summary>
        public int ExtraItcOperators { get; set; }

        /// <summary>Максимум класів, що виселяються одним ITC-EVICT-CHAIN ходом.</summary>
        public int EvictChainMaxClasses { get; set; }

        /// <summary>
        /// Семантичний адаптер операторів: "series" (типово, поведінка AcaTime)
        /// або "itc" (цикл ITC-операторів: класовий скан, подвійний скан,
        /// eviction-chain). Типово series — AcaTime не змінюється.
        /// </summary>
        public string Adapter { get; set; }

        /// <summary>Ліміт вузлів backtracking-вставки у ITC-EVICT-CHAIN.</summary>
        public int EvictChainNodeCap { get; set; }

        /// <summary>Кількість незалежних цілей у opt-in room-aware eviction operator.</summary>
        public int EvictChainAttempts { get; set; }

        /// <summary>
        /// Stage 1 non-ML heuristic for TryEvictChainMove: hotspot+exploration targeting,
        /// O(20) indexed blocker/2-hop pre-screening, in-place touched-only trials (0 clones on miss),
        /// and D0-first blocker reinsertion. Off by default.
        /// </summary>
        public bool EvictChainTopologyHeuristic { get; set; }

        // ── Stage 2 dense local move-transition collection (Path 1 Jev-JEPA) ──

        /// <summary>Увімкнути логування локальних переходів підграфа для навчання Move-Jev-JEPA (типово false).</summary>
        public bool MoveLogEnabled { get; set; }

        /// <summary>Шлях до JSONL-файлу переходів для MoveLogEnabled.</summary>
        public string? MoveLogFile { get; set; }

        /// <summary>Раз на скільки ітерацій GA робити один зонд переходів.</summary>
        public int MoveLogEveryNIterations { get; set; }

        /// <summary>Максимум decision-груп за один запуск.</summary>
        public int MoveLogMaxGroups { get; set; }

        /// <summary>Максимум кандидат-доменів у кожній групі (1..32).</summary>
        public int MoveLogMaxCandidates { get; set; }

        /// <summary>Чи зондувати відкладений 2-кроковий виграш delta_2 (типово true).</summary>
        public bool MoveLogComputeDelta2 { get; set; }

        // ── Stage 4 live Path 1 Move-Jev-JEPA domain ranking (opt-in) ─────

        /// <summary>Увімкнути amortized Jev-JEPA вибір кандидат-доменів у TryEvictChainMove (типово false).</summary>
        public bool MoveJevJepaEnabled { get; set; }

        /// <summary>Шлях до експортованого JSON-файлу Stage 3b Move-Jev-JEPA моделі.</summary>
        public string? MoveJevJepaModelFile { get; set; }

        /// <summary>Максимум кандидатів перед латентним скорингом (2..32, типово 12).</summary>
        public int MoveJevJepaMaxCandidates { get; set; }

        /// <summary>Кількість top-K кандидатів для exact verification (1..8, типово 3).</summary>
        public int MoveJevJepaTopK { get; set; }

        /// <summary>Використовувати 2-кроковий скоринг score_d12 замість 1-крокового score_d1 (типово false).</summary>
        public bool MoveJevJepaUseDelta12 { get; set; }

        // ── Stage 5 / Milestone 1 Move-Jev-JEPA v3 Meta-Solver (opt-in) ───

        /// <summary>Використовувати єдиний клон у TryRoomAwareEvictChainMove для чесного порівняння (типово false).</summary>
        public bool EvictChainSingleClone { get; set; }

        /// <summary>Увімкнути Module A: крос-серійне cost-aware портфоліо Jev-JEPA у OP:12 (типово false).</summary>
        public bool MoveJevJepaPortfolioEnabled { get; set; }

        /// <summary>Кількість кандидат-серій для спільного латентного скринінгу у Module A (2..24, типово 8).</summary>
        public int MoveJevJepaPortfolioSeries { get; set; }

        /// <summary>Кількість глобальних top-K пар для точної верифікації у Module A (1..12, типово 3).</summary>
        public int MoveJevJepaGlobalTopK { get; set; }

        /// <summary>Коефіцієнт штрафу за очікувану вартість відкатів λ_cost (0..5, типово 0.35).</summary>
        public double MoveJevJepaCostPenalty { get; set; }

        /// <summary>Поріг dead-end пропуску точної верифікації τ_skip (типово -1e9 = вимкнено).</summary>
        public double MoveJevJepaSkipThreshold { get; set; }

        /// <summary>Адаптивно масштабувати globalTopK у Module A за відношенням вартості сурогату до точної перевірки (типово false).</summary>
        public bool MoveJevJepaAdaptiveTopK { get; set; }

        /// <summary>Максимальний budget точних перевірок у адаптивному режимі globalTopK (1..16, типово 10).</summary>
        public int MoveJevJepaMaxGlobalTopK { get; set; }

        /// <summary>Увімкнути Module D: онлайн-адаптер RLS/LinUCB поверх латентів JEPA (типово false).</summary>
        public bool MoveJevJepaOnlineAdapterEnabled { get; set; }

        /// <summary>Фактор забування γ для RLS в онлайн-адаптері (0.90..1.0, типово 0.995).</summary>
        public double MoveJevJepaTtaForgetting { get; set; }

        /// <summary>Коефіцієнт LinUCB-дослідження β_0 при стагнації (0.0..2.0, типово 0.25).</summary>
        public double MoveJevJepaTtaUcbBeta { get; set; }

        /// <summary>Початкова L2-регуляризація λ_reg онлайн-адаптера (0.1..1000.0, типово 10.0).</summary>
        public double MoveJevJepaTtaReg { get; set; }

        /// <summary>Увімкнути Module B: 2-крокове немонотонне тунелювання при плато (типово false).</summary>
        public bool MoveJevJepaTunnelEnabled { get; set; }

        /// <summary>Мінімальна стагнація перед запуском 2-крокового тунелювання (0..1000, типово 8).</summary>
        public int MoveJevJepaTunnelMinStagnation { get; set; }

        /// <summary>Максимум точних перевірок 2-го кроку під час тунелювання (1..8, типово 3).</summary>
        public int MoveJevJepaTunnelMaxFollowUps { get; set; }

        /// <summary>Мінімальний сумарний прогноз (predD1Norm + predD2Norm) для запуску тунелювання (-5..5, типово 0.05).</summary>
        public double MoveJevJepaTunnelMinNetPred { get; set; }

        /// <summary>Увімкнути Module C: JEPA-керований стратегічний ILS + LatentTabuMemory (типово false).</summary>
        public bool MoveJevJepaLatentIlsEnabled { get; set; }

        /// <summary>Кількість кандидат-серій для латентного ILS-збурення (2..24, типово 8).</summary>
        public int MoveJevJepaLatentIlsCandidates { get; set; }

        /// <summary>Вага латентної дистанції виходу α у ILS kick-score (0..10, типово 1.0).</summary>
        public double MoveJevJepaLatentIlsEscapeWeight { get; set; }

        /// <summary>Вага прогнозу відновлення β у ILS kick-score (0..10, типово 0.75).</summary>
        public double MoveJevJepaLatentIlsUnlockWeight { get; set; }

        /// <summary>Штраф η за схожість із недавніми стагнованими басейнами в LatentTabuMemory (0..10, типово 1.5).</summary>
        public double MoveJevJepaLatentIlsTabuWeight { get; set; }

        /// <summary>Автоматично балансувати між точним Tier-0/1 пошуком і JEPA+TTA за онлайн Discounted-UCB VoI-гейтом (типово false).</summary>
        public bool MoveJevJepaAutoGate { get; set; }

        /// <summary>Мінімальна глобальна стагнація найкращого результату перед запуском Module C Latent ILS (0..1000, типово 40).</summary>
        public int MoveJevJepaLatentIlsMinStagnation { get; set; } = 40;

        /// <summary>Використовувати скомпільований UserFunctions.SlotValueEstimations як fallback теплової карти цільових клітин і гарячих точок, коли _cheapEngine недоступний (типово false).</summary>
        public bool MoveJevJepaSlotValueHeatEnabled { get; set; }

        /// <summary>Увімкнути black-box онлайн-пам'ять активності серій з cooldown для мертвих/затиснутих серій (типово false).</summary>
        public bool MoveJevJepaSeriesMemoryEnabled { get; set; }

        /// <summary>Увімкнути обхід JEPA-моделі в OP:11 (PopulationEvictChainItc), залишаючи нейро-скринінг лише в Portfolio OP:12 (типово false).</summary>
        public bool MoveJevJepaSkipOp11 { get; set; }

        /// <summary>Увімкнути строгий таргет для онлайн-адаптера TTA (delta==0 штрафується як марна спроба, кліфи як infeasible; типово false).</summary>
        public bool MoveJevJepaStrictPosTta { get; set; }

        /// <summary>
        /// Кількість ітерацій алгоритму
        /// </summary>
        public int GeneticIterations { get; set; }

        /// <summary>
        /// Кількість незалежних стартових рішень, які будуть створені Default-алгоритмом.
        /// </summary>
        public int InitialPopulationSize { get; set; }

        /// <summary>
        /// Кількість блоків, які HGT переносить в одному offspring.
        /// </summary>
        public int HgtBlockCount { get; set; }

        /// <summary>
        /// Кількість HGT offspring-ів, які перевіряються перед Genetic-проходом.
        /// </summary>
        public int HgtAttempts { get; set; }

        public int KickAfterStagnation { get; set; }
        public int KickSeriesCount { get; set; }
        public int KickLocalIterations { get; set; }
        public int KickBranches { get; set; }
        public int KickTimeoutInSeconds { get; set; }
        public int PopulationBranches { get; set; }
        public int PopulationBranchIterations { get; set; }
        public int DeltaTransferIterations { get; set; }
        public int MaxParallelBranches { get; set; }
        public int IntraBranchPopulationSize { get; set; }
        public int OperationAttemptsPerIteration { get; set; }
        public int MutationTournamentAttempts { get; set; }
        public int MutationDomainCandidates { get; set; }
        public bool AdaptiveOperationPortfolio { get; set; }
        public double PopulationBranchMinimumScoreRatio { get; set; }
        public int PopulationBranchStagnationLimit { get; set; }
        public int DestroyRepairSeriesCount { get; set; }
        public int DestroyRepairMaxMilliseconds { get; set; }
        public int DestroyRepairMaxAcceptedLoss { get; set; }
        public int DestroyRepairAttempts { get; set; }

        /// <summary>
        /// Кількість легких мутацій для повторного спуску після прийнятої
        /// втрати destroy-repair. 0 = стара поведінка (без спуску).
        /// </summary>
        public int DestroyRepairRelocalIterations { get; set; }

        /// <summary>
        /// Скільки ітерацій без покращення запускають ILS-епізод
        /// (kick робочого базису в гірший басейн з наступним відновленням).
        /// 0 = вимкнено.
        /// </summary>
        public int IlsStagnationLimit { get; set; }

        /// <summary>
        /// Бюджет ітерацій на відновлення після ILS-kick.
        /// </summary>
        public int IlsRepairIterations { get; set; }

        /// <summary>
        /// Кількість серій у ILS-kick (розмір збурення).
        /// </summary>
        public int IlsKickSeriesCount { get; set; }

        /// <summary>
        /// Втрата, прийнятна для ILS-kick relocation серії (chain-relocate
        /// без воріт на покращення). 0 = старий TryPerturb-режим.
        /// </summary>
        public int IlsChainKickLoss { get; set; }

        /// <summary>
        /// Кількість послідовних chain-kick ходів в одному ILS-збуренні
        /// (кумулятивна втрата обмежена IlsChainKickLoss).
        /// </summary>
        public int IlsChainKickMoves { get; set; }

        /// <summary>
        /// Chain-relocate: true = турнірний скан (серія × домен × B, найкраща
        /// дельта), false = легаси-режим (випадкова серія, перше покращення).
        /// </summary>
        public bool ChainDirected { get; set; }

        /// <summary>
        /// Інтервал HGT-міграції (ітерацій): вікно прийнятих подій лідера
        /// реплається на laggard. 0 = вимкнено.
        /// </summary>
        public int HgtInterval { get; set; }

        /// <summary>
        /// Бюджет паралельних потоків: 0 = авто (ProcessorCount - 1, cgroup-aware),
        /// N = жорсткий ліміт (для deployment з обмеженими ресурсами).
        /// </summary>
        public int ParallelLineages { get; set; }

        /// <summary>
        /// Дешева інкрементальна оцінка користувацьких правил (чорна скірня,
        /// з верифікацією і відкатом на повну оцінку). false = класична повна оцінка.
        /// </summary>
        public bool CheapEvaluation { get; set; }

        /// <summary>
        /// Шлях до ITC-2019 meta.json для нативної інкрементальної O(Δ) оцінки замість монолітного Roslyn-скрипта (порожній = вимкнено).
        /// </summary>
        public string ItcMetaFile { get; set; } = string.Empty;

        /// <summary>
        /// Чи оптимізувати призначення аудиторій (1-room-per-class, SameRoom, SameAttendees travel) спільно під час інкрементальної оцінки ITC (типово true).
        /// </summary>
        public bool ItcJointRoomEnabled { get; set; } = true;

        /// <summary>
        /// Період запуску макро-оператора OP:14 (ItcMacroLns) при Adapter=itc та ExtraItcOperators >= 6 (кожну N-ту ітерацію, типово 36).
        /// </summary>
        public int ItcMacroLnsPeriod { get; set; } = 36;

        /// <summary>
        /// Stage 2.1: шлях до NDJSON-трейсу макро-спроб OP:14 (ItcMacroLnsTracer).
        /// Порожній = колектор вимкнено, нульовий вплив на бойові таймінги.
        /// </summary>
        public string ItcMacroLnsTraceFile { get; set; } = string.Empty;

        /// <summary>
        /// Stage 3 Крок 0: NDJSON-діагностика басейнів (ILS-епізоди + пари витіснень).
        /// Порожній = вимкнено (дефолт), нульовий вплив на бойовий пошук.
        /// </summary>
        public string BasinDiagFile { get; set; } = string.Empty;

        /// <summary>
        /// Stage 3: режим basin-escape поверх ILS — "none" (дефолт) | "random" | "jev_jepa".
        /// </summary>
        public string ItcBasinEscapeMode { get; set; } = "none";

        /// <summary>Stage 3: кожен N-й стагнаційний епізод ILS робить кластерний escape (дефолт 6).</summary>
        public int ItcBasinEscapePeriod { get; set; } = 6;

        /// <summary>Stage 3: розмір кластера класів для escape (дефолт 6, рухаємо до 4–6 класів).</summary>
        public int ItcBasinEscapeClusterSize { get; set; } = 6;

        /// <summary>Stage 3: вага новизни басейну в JEV-скоре (дефолт 0.5).</summary>
        public double ItcBasinEscapeBeta { get; set; } = 0.5;

        /// <summary>
        /// Крок 2: skip OP:14 після elapsed_frac > tau (0 = вимкнено, дефолт).
        /// Обґрунтування: на held-out tg-spr18 skip 30% пізніх викликів зберігає
        /// 97.6% gain і 98% win-calls, економлячи 29.5% call_ms.
        /// </summary>
        public double ItcMacroLnsMaxProgressFrac { get; set; }

        /// <summary>
        /// Крок 2: адаптивний backoff періоду OP:14 (36→72→144→…→240) після серії
        /// порожніх викликів, скидання при перемозі + cooldown нещодавно
        /// провалених таргетів. Дефолт false — ga_lns_itcinc не змінюється.
        /// </summary>
        public bool ItcMacroLnsAdaptiveBackoff { get; set; }

        /// <summary>
        /// Трек B1: період внутрішньопошукового Room Polish (кожну N-ту ітерацію,
        /// лише коли є ItcIncrementalEvaluator і in-place дозволено). 0 = вимкнено (дефолт).
        /// </summary>
        public int ItcRoomPolishPeriod { get; set; }

        /// <summary>
        /// Трек B1: максимум класів-кандидатів за один прохід Room Polish.
        /// </summary>
        public int ItcRoomPolishMaxClasses { get; set; } = 96;

        /// <summary>
        /// Трек B1: бюджет часу на один прохід Room Polish, мс (0 = без ліміту).
        /// </summary>
        public long ItcRoomPolishBudgetMs { get; set; } = 5;

        /// <summary>
        /// Opt-in OP:15 (ITC TimeSwap): swap a hot class against the single hard
        /// blocker of a cheaper time. Off by default so that
        /// <c>ga_lns_roompolish</c> on tg-fal17/tg-spr18 keeps its exact portfolio.
        /// Turning it on also lets OP:11/OP:12 run under
        /// <see cref="ItcEvictBudgetMs"/> instead of spending ~100–200 ms per call
        /// on a neighbourhood that cannot move a saturated hard grid at all.
        /// </summary>
        public bool ItcTimeSwapEnabled { get; set; }

        /// <summary>Period of OP:15 in the itc portfolio (every N-th iteration; 0 = disabled).</summary>
        public int ItcTimeSwapPeriod { get; set; } = 4;

        /// <summary>Wall-clock cap of a single OP:15 attempt, ms.</summary>
        public long ItcTimeSwapBudgetMs { get; set; } = 15;

        /// <summary>How many of the hottest classes OP:15 considers as the swap anchor.</summary>
        public int ItcTimeSwapHotClasses { get; set; } = 8;

        /// <summary>How many candidate times OP:15 scans per side of the swap.</summary>
        public int ItcTimeSwapCandLimit { get; set; } = 48;

        /// <summary>
        /// Let OP:15 accept a score-neutral swap (plateau unlock) once the run has
        /// stagnated for at least this many iterations. 0 disables neutral swaps.
        /// </summary>
        public int ItcTimeSwapNeutralMinStagnation { get; set; } = 10;

        /// <summary>
        /// Opt-in non-monotone acceptance for the ITC plateau operators (OP:15 TimeSwap,
        /// OP:14 MacroLNS, and the in-search room polish). A move may lose up to the
        /// current slack and still be kept, which lets the search cross the local optimum
        /// that all three lums seeds hit at an identical cost. The slack cools linearly to
        /// zero over the run and hard violations are never allowed to grow, so the final
        /// state is never worse than the incumbent on the hard key.
        /// <para>
        /// Off by default: <c>ga_lns_roompolish</c> on tg-fal17/tg-spr18 keeps its exact
        /// monotone behaviour.
        /// </para>
        /// </summary>
        public bool ItcPlateauAcceptEnabled { get; set; }

        /// <summary>Initial slack of the plateau acceptance, in ITC score units (cooled to 0).</summary>
        public int ItcPlateauSlackStart { get; set; } = 150;

        /// <summary>Keep score-neutral moves while the plateau acceptance is on.</summary>
        public bool ItcPlateauNeutralAlways { get; set; } = true;

        /// <summary>
        /// Fraction of the run after which the slack is already zero (1 = cool to the very
        /// end, 0.5 = half the run accepts worsening moves). 0 disables cooling.
        /// </summary>
        public double ItcPlateauCoolFrac { get; set; } = 0.8;

        /// <summary>
        /// Drive the plateau slack from stagnation instead of the wall clock. 0 keeps the
        /// historical time-based cooling. When &gt; 0 the slack stays at zero while the run
        /// is still improving, jumps to <see cref="ItcPlateauSlackStart"/> after this many
        /// iterations without a new best, then cools linearly over the next
        /// <see cref="ItcPlateauReheatAfter"/> iterations and repeats.
        /// <para>
        /// Why: on lums-fal17 every improvement lands in the first second and the remaining
        /// 57 s are flat, so a clock-based window had already cooled to zero before any
        /// worsening move was even tried (<c>slackWins=0</c>).
        /// </para>
        /// </summary>
        public int ItcPlateauStagnationTrigger { get; set; }

        /// <summary>
        /// Length (iterations) of one stagnation-driven slack cycle: the slack cools from
        /// <see cref="ItcPlateauSlackStart"/> to zero over this many iterations and then
        /// re-heats. Only used when <see cref="ItcPlateauStagnationTrigger"/> &gt; 0.
        /// </summary>
        public int ItcPlateauReheatAfter { get; set; } = 2000;

        /// <summary>
        /// Opt-in RNG diversification of the ITC operators: the hot-class order and the
        /// candidate order are tie-broken/shuffled from <see cref="RandomSeed"/>, so two seeds
        /// no longer walk byte-identical trajectories. Off = deterministic order.
        /// </summary>
        public bool ItcDiversifyEnabled { get; set; }

        /// <summary>
        /// Opt-in ITC ruin-and-recreate: the ILS perturbation removes this many classes and
        /// reinserts them greedily instead of moving two single-class "series" (which is a
        /// no-op in ITC, where one series == one class).
        /// </summary>
        public bool ItcRuinRecreateEnabled { get; set; }

        /// <summary>Lower bound of the number of classes removed by one ITC ruin.</summary>
        public int ItcRuinRecreateMin { get; set; } = 6;

        /// <summary>Upper bound of the number of classes removed by one ITC ruin.</summary>
        public int ItcRuinRecreateMax { get; set; } = 12;

        /// <summary>
        /// Фаза 1A: обирати кластер ruin через онлайн JEV-JEPA (P_feas * JEV) замість
        /// випадкового якоря. Дефолт false — random ruin лишається біт-в-біт як був.
        /// </summary>
        public bool ItcJepaRuinEnabled { get; set; }

        /// <summary>
        /// Авто-скіп ruin: після 20 оновлень, якщо максимальна P_feas по всіх кандидатах
        /// нижча за цей поріг, спроба пропускається (з 10% exploration, щоб гейт не заклинило).
        /// </summary>
        public double ItcJepaRuinSkipThreshold { get; set; } = 0.15;

        /// <summary>Вага новизни в JEV-частині оцінки кластера для ruin (дефолт 0.5).</summary>
        public double ItcJepaRuinBeta { get; set; } = 0.5;

        /// <summary>
        /// Фаза 1B: авто-тротлінг частоти ruin за онлайн-оцінкою корисності (P_useful).
        /// <para>
        /// P_feas і далі ранжує кластери, але кількість викликів регулює окремий сигнал: коли
        /// після прийнятих ruin-ходів best не покращується ні негайно, ні за 25 ітерацій
        /// (tg: 2000+ викликів, strict=0 — чистий оверхед), інтервал між викликами зростає до
        /// 400 ітерацій, і ruin працює як рідкісний зонд. Один корисний зонд повертає інтервал
        /// до 1. Дефолт true, але діє лише разом з <see cref="ItcJepaRuinEnabled"/>.
        /// </para>
        /// </summary>
        public bool ItcJepaRuinAutoThrottle { get; set; } = true;

        /// <summary>
        /// Фаза 1B, крок 2: той самий онлайн OnlineRuinJepa для AcaTime OP:13
        /// (<c>TryClusterRuinRepair</c>), без жодної прив'язки до ITC-моделі. Дефолт false.
        /// </summary>
        public bool AcaTimeJepaRuinEnabled { get; set; }

        /// <summary>Фаза 1B: P_useful авто-тротлінг для AcaTime OP:13 (діє лише разом з <see cref="AcaTimeJepaRuinEnabled"/>).</summary>
        public bool AcaTimeJepaRuinAutoThrottle { get; set; } = true;

        /// <summary>
        /// Спринт 2B, Level-2: ОДИН універсальний мета-солвер над п'ятьма ручками пошуку.
        /// <para>
        /// На ITC ручки: 0 — OP:9..12 (локальні ходи + ланцюги витіснень), 1 — OP:14 (macro-LNS),
        /// 2 — OP:15 (TimeSwap із внутрішнім slack), 3 — JEPA Cluster Ruin, 4 — Room Polish.
        /// На AcaTime: 0..3 — OP:9/10/11/12, 4 — гібридний (структурний + латентний) OP:13.
        /// Ніяких ручних прапорців під інстанс: контекст (Z_s + ковзні ознаки вікна) сам вирішує,
        /// яка ручка зараз платить. OP:16 (feasibility repair) лишається автоматичним і
        /// викликається лише при hardVio &gt; 0 або roomConf &gt; 0.
        /// </para>
        /// </summary>
        public bool JevJepaMetaEnabled { get; set; }

        /// <summary>
        /// Контрольний арм 2B: ті самі п'ять ручок під класичним контекстно-вільним UCB1
        /// (без Z_s, без JEPA-предиктора, без відкладеного кредиту).
        /// </summary>
        public bool UcbMetaBanditEnabled { get; set; }

        /// <summary>
        /// Контрольний арм 2B: ті самі п'ять ручок у фіксованій рівномірній ротації
        /// (iteration % 5), без контролера й без JEPA — щоб відокремити внесок самого набору ручок.
        /// </summary>
        public bool JevJepaMetaFixedRotation { get; set; }

        /// <summary>
        /// Opt-in: stop spending runs on operations that cannot pay. OP:16 is skipped when the
        /// schedule is already feasible, and any of OP:10/OP:11/OP:12 that returned zero
        /// reward over the first <see cref="ItcUselessOpProbeCalls"/> calls is dropped from the
        /// rotation. Off = the historical fixed rotation.
        /// </summary>
        public bool ItcSkipUselessOps { get; set; }

        /// <summary>Number of calls after which a zero-reward operator is considered useless.</summary>
        public int ItcUselessOpProbeCalls { get; set; } = 40;

        /// <summary>
        /// Opt-in fast list initialisation. <c>FillMissingRooms</c> used to run a depth-5 room
        /// BFS for <em>every</em> class without a room before even trying a free one, which is
        /// what made iku-fal17 spend 636 s before the first iteration. When on, a free room is
        /// placed greedily first and the BFS only runs when every allowed room is occupied,
        /// with <see cref="ItcInitBfsCap"/> bounding the total number of BFS calls.
        /// </summary>
        public bool ItcInitFastFill { get; set; }

        /// <summary>Maximum room-BFS calls one <c>FillMissingRooms</c> pass may make.</summary>
        public int ItcInitBfsCap { get; set; } = 200;

        /// <summary>
        /// Wall-clock budget for all room repair during initialisation (greedy placement is not
        /// counted). A single depth-5 room BFS costs ~1.2 s on iku-fal17, so a call cap alone is
        /// not enough: 200 calls still cost four minutes.
        /// </summary>
        public int ItcInitRoomBudgetMs { get; set; } = 15000;

        /// <summary>
        /// Measure the run budget from the start of the <em>search</em> instead of the start of
        /// the process. iku-fal17 needs 636 s for the model build + seed sync, so a 180 s
        /// timeout cancelled the token before the first iteration and the run exported an
        /// untouched seed with zero operations.
        /// </summary>
        public bool ItcBudgetFromSearchStart { get; set; }

        /// <summary>
        /// Extra wall clock granted to the initialisation phase when
        /// <see cref="ItcBudgetFromSearchStart"/> is on (the outer cancellation is pushed out by
        /// this much so the search itself still gets its full budget).
        /// </summary>
        public int ItcInitBudgetSeconds { get; set; } = 300;

        /// <summary>
        /// Opt-in fair dispatch: when several periodic operators claim the same iteration, hand
        /// it to the one that has waited longest instead of letting the first test win. With
        /// OP:16 on period 3 and OP:14 on period 36, 36 % 3 == 0 meant OP:14 never ran at all.
        /// </summary>
        public bool ItcPeriodicFairDispatch { get; set; }

        /// <summary>
        /// Opt-in determinism for the ITC path: seed the search RNG from
        /// <see cref="RandomSeed"/> and replace the per-call wall-clock budgets of OP:15 with a
        /// deterministic work counter, so two runs with the same seed and the same iteration
        /// budget produce the same trajectory.
        /// </summary>
        public bool ItcDeterministicEnabled { get; set; }

        /// <summary>
        /// Candidate evaluations allowed per OP:15 call when
        /// <see cref="ItcDeterministicEnabled"/> is on (replaces the millisecond budget).
        /// </summary>
        public int ItcDeterministicWorkBudget { get; set; } = 4000;

        /// <summary>
        /// Opt-in perf: skip the per-iteration whole-schedule <c>ScheduleGenome.FromSlots</c>
        /// snapshot and the per-offspring delta diff. Those exist only for HGT/delta transfer;
        /// when nothing consumes them they cost ~12000 slot copies per iteration.
        /// </summary>
        public bool ItcSkipGenomeDelta { get; set; }

        /// <summary>
        /// Opt-in lexicographic feasibility repair for hard-infeasible ITC schedules
        /// (iku-fal17: roomConf 119, hardSR 3, hardVio 4). The operator returns
        /// immediately when the schedule has no hard violation and no room conflict,
        /// so feasible instances pay nothing.
        /// </summary>
        public bool ItcFeasibilityRepairEnabled { get; set; }

        /// <summary>Period of the feasibility repair in the itc portfolio (0 = disabled).</summary>
        public int ItcFeasibilityRepairPeriod { get; set; } = 3;

        /// <summary>Wall-clock cap of one feasibility-repair call, ms.</summary>
        public long ItcFeasibilityRepairBudgetMs { get; set; } = 40;

        /// <summary>
        /// Only honoured when <see cref="ItcTimeSwapEnabled"/> is on: per-call wall-clock
        /// budget of the eviction-chain operators (OP:11/OP:12). 0 = keep the historical
        /// unbounded behaviour. The ITC diag showed 98–195 ms per call with zero wins on
        /// lums, which starved OP:14/OP:15 down to 7 calls per 20 s.
        /// </summary>
        public long ItcEvictBudgetMs { get; set; } = 8;

        /// <summary>
        /// FLAT-дзеркало генома: бітсети (teacher/group × day,pair), фаза 1a —
        /// телеметрія (диференціал з словниками, нуль змін поведінки).
        /// </summary>
        public bool FlatIndex { get; set; }

        /// <summary>FLAT-фаза 1b: precheck валідації з бітсетів (потрібен FlatIndex).</summary>
        public bool FlatIndexPrecheck { get; set; }

        /// <summary>
        /// Діагностика операцій: -1 = звичайний цикл (2:2:1:1:1);
        /// 0..6 = виконувати лише цю операцію (0,3=short, 1,4=long, 2=swap,
        /// 5=destroy, 6=chain-relocate).
        /// </summary>
        public int OnlyOperation { get; set; }

        // ── Dataset collection for learned decision / world models ──────────
        // Off by default: production behaviour is byte-identical when these
        // are unset. The snapshot writer dumps a compact state card at
        // stagnation; the counterfactual harness forks the state and runs
        // each listed operation so we get unbiased labels instead of
        // on-policy imitation data.

        /// <summary>Увімкнути збір снапшотів стану (off за замовчуванням).</summary>
        public bool SnapshotEnabled { get; set; }

        /// <summary>Каталог для instance/snapshot/decisions/transitions файлів.</summary>
        public string? SnapshotDirectory { get; set; }

        /// <summary>Ідентифікатор рану в іменах файлів (null = згенерувати).</summary>
        public string? SnapshotRunId { get; set; }

        /// <summary>Кожні N ітерацій перевіряти, чи варто знімати снапшот.</summary>
        public int SnapshotEveryNIterations { get; set; }

        /// <summary>Мінімальна стагнація (ітерацій без покращення) для снапшота.</summary>
        public int SnapshotMinStagnation { get; set; }

        /// <summary>Максимум снапшотів на ран (0 = без ліміту).</summary>
        public int SnapshotMaxStates { get; set; }

        /// <summary>Запускати counterfactual-форки для кожного снапшота.</summary>
        public bool CounterfactualEnabled { get; set; }

        /// <summary>
        /// Яку лінію пулу зніматив: best (типово), worst, random, all.
        /// Основні покращення часто дає гірша/дивергентна лінія, не best.
        /// </summary>
        public string CounterfactualSource { get; set; }

        /// <summary>
        /// Список операторів через кому (напр. "1,2,5,6,8"). Порожньо = авто:
        /// ITC-адаптер → "9,10,11", інакше → "1,3,2,5,6,8".
        /// </summary>
        public string CounterfactualOps { get; set; }

        /// <summary>Повторів на оператор (усереднення стохастичного результату).</summary>
        public int CounterfactualRepeats { get; set; }

        /// <summary>
        /// Кроків легкого повторного спуску після оператора (0 = лише
        /// безпосередній gain). Для destroy/repair це важливіше за миттєвий
        /// ефект: оператор може прийняти втрату і відновитися.
        /// </summary>
        public int CounterfactualHorizon { get; set; }

        /// <summary>Сумарний бюджет часу на counterfactual-форки за ран, мс.</summary>
        public int CounterfactualMaxMilliseconds { get; set; }

        /// <summary>Базовий seed для форків (0 = фіксований внутрішній).</summary>
        public int RandomSeed { get; set; }

        // ── Trajectory log (learned meta-model / run-racing data) ────────────
        // Off by default; production behaviour is unchanged when unset. When
        // enabled, the main GA loop appends one JSON line per sample
        // (elapsed_ms, iteration, score, best_score, base_score, stagnation)
        // to TrajectoryFile, plus a final:true line when the run ends. This is
        // the data for a small world model that predicts the final score from
        // an early trajectory prefix (best-of-k / racing oracle).

        /// <summary>Увімкнути лог траєкторії пошуку (off за замовчуванням).</summary>
        public bool TrajectoryEnabled { get; set; }

        /// <summary>Файл для JSONL траєкторії рану.</summary>
        public string? TrajectoryFile { get; set; }

        /// <summary>Мінімальний інтервал між точками траєкторії, мс (0 = кожна ітерація).</summary>
        public int TrajectoryEveryMs { get; set; }

        // ── Restart-if-bad (run-level Jev policy on the world model) ────────
        // Off by default. When enabled, at RestartProbeMs the world model
        // predicts the final score from the trajectory prefix; if it falls
        // below the threshold, the live lineage is abandoned and a fresh one
        // starts with the remaining budget. best-so-far is kept, so the final
        // result is never worse than without the hook.

        /// <summary>Увімкнути restart-if-bad за прогнозом world-моделі (off за замовчуванням).</summary>
        public bool RestartEnabled { get; set; }

        /// <summary>Файл world-моделі (експортований export_world_model.py).</summary>
        public string? RestartModelFile { get; set; }

        /// <summary>Час проби прогнозу, мс від старту рану.</summary>
        public int RestartProbeMs { get; set; }

        /// <summary>Поріг restart: predicted final нижче порогу → рестарт (0 = поріг із файлу моделі).</summary>
        public double RestartThreshold { get; set; }

        // ── Strategic (meta-controller) action collection ───────────────────
        // The second dataset layer: instead of forking one cheap operator, fork
        // the whole state and spend a fixed wall-clock budget on a strategic
        // action (continue / repair / perturb / switch portfolio / stop).
        // Off by default; production behaviour is unchanged when unset.

        /// <summary>Увімкнути збір strategic-action даних (off за замовчуванням).</summary>
        public bool StrategicActionsEnabled { get; set; }

        /// <summary>
        /// Список стратегічних дій через кому:
        /// continue, repair, perturb, switch_portfolio, stop. Можна задати
        /// бюджет дії як "repair:2500". Порожньо = v1-набір.
        /// </summary>
        public string StrategicActionSet { get; set; }

        /// <summary>Бюджет однієї стратегічної дії, мс.</summary>
        public int StrategicActionBudgetMs { get; set; }

        /// <summary>Повторів на дію (стохастичне усереднення).</summary>
        public int StrategicActionRepeats { get; set; }

        /// <summary>Максимум станів з strategic-action форками за ран (0 = без ліміту).</summary>
        public int StrategicActionMaxStates { get; set; }

        /// <summary>Кожні N ітерацій перевіряти, чи варто знімати strategic-стан.</summary>
        public int StrategicActionEveryNIterations { get; set; }

        /// <summary>Мінімальна стагнація для strategic-стана.</summary>
        public int StrategicActionMinStagnation { get; set; }

        /// <summary>
        /// Мінімальний інтервал між strategic-станами, мс. Дозволяє збирати
        /// пізні checkpoint-и, а не спалювати всі стани на старті.
        /// </summary>
        public int StrategicActionMinIntervalMs { get; set; }

        /// <summary>Сумарний бюджет часу на strategic-action форки за ран, мс.</summary>
        public int StrategicActionMaxMilliseconds { get; set; }

        /// <summary>
        /// Після стратегічної дії продовжити нормальний пошук на цей бюджет
        /// (мс) і записати long-horizon recovery. 0 = лише миттєвий ефект.
        /// </summary>
        public int StrategicActionRecoveryMs { get; set; }

        /// <summary>Яку лінію пулу знімати: best (типово), worst, random, all.</summary>
        public string StrategicActionSource { get; set; }

        // ── Runtime controller (L2: safe online deviations) ────────────────
        // Unlike StrategicActionsEnabled (which forks and discards), the
        // runtime controller executes the best verified action on the live
        // search state. It only adopts a complete state that beats the source,
        // so the exact solver remains the guarantee.

        /// <summary>Увімкнути безпечний runtime-контролер (off за замовчуванням).</summary>
        public bool RuntimeControllerEnabled { get; set; }

        /// <summary>
        /// Дії, які контролер пробує на клонах:
        /// targeted_lns,perturb,diversify,exact_sub,continue.
        /// </summary>
        public string RuntimeControllerActionSet { get; set; }

        /// <summary>Бюджет однієї дії контролера, мс.</summary>
        public int RuntimeControllerBudgetMs { get; set; }

        /// <summary>
        /// Recovery-горизонт після дії, мс. 0 = оцінювати лише безпосередній
        /// стан; >0 = дозволити дії відновитися перед порівнянням.
        /// </summary>
        public int RuntimeControllerRecoveryMs { get; set; }

        /// <summary>Максимум checkpoint-ів за один ран (0 = без ліміту).</summary>
        public int RuntimeControllerMaxCheckpoints { get; set; }

        /// <summary>Кожні N ітерацій перевіряти checkpoint.</summary>
        public int RuntimeControllerEveryNIterations { get; set; }

        /// <summary>
        /// Мінімальний інтервал між checkpoint-ами, мс. Це головний спосіб
        /// розподілити спроби по всьому рану, а не спалити їх на старті.
        /// </summary>
        public int RuntimeControllerMinIntervalMs { get; set; }

        /// <summary>Мінімальна стагнація для checkpoint.</summary>
        public int RuntimeControllerMinStagnation { get; set; }

        /// <summary>Сумарний бюджет контролера за ран, мс.</summary>
        public int RuntimeControllerMaxMilliseconds { get; set; }

        /// <summary>Мінімальний exact-verification gain над source для адопції.</summary>
        public int RuntimeControllerMinGain { get; set; }

        /// <summary>
        /// Сила perturb-стрибка контролера (0 = взяти з solver-параметрів).
        /// Більша втрата дозволяє вийти з локального басейну.
        /// </summary>
        public int RuntimeControllerPerturbLoss { get; set; }

        /// <summary>Кількість chain-kick moves для perturb (0 = solver).</summary>
        public int RuntimeControllerPerturbMoves { get; set; }

        /// <summary>
        /// Максимальна сума reward останніх операцій, за якої контролер
        /// дозволяє perturb. -1 = вимкнено. 0 = лише коли пошук не давав
        /// покращень (Jev trajectory gate).
        /// </summary>
        public int RuntimeControllerMaxRecentReward { get; set; }

        /// <summary>Скільки останніх операцій сумувати для gate.</summary>
        public int RuntimeControllerRecentRewardWindow { get; set; }

        // ── Candidate-level collection (neighbourhood ranking) ─────────────
        // Instead of one global action per state, generate many concrete
        // neighbourhoods and measure the exact repair outcome of each.

        /// <summary>Увімкнути збір candidate-level даних.</summary>
        public bool CandidateCollectionEnabled { get; set; }

        /// <summary>Максимум кандидатів на стан.</summary>
        public int CandidateMaxPerState { get; set; }

        /// <summary>Бюджет exact/targeted repair одного кандидата, мс.</summary>
        public int CandidateBudgetMs { get; set; }

        /// <summary>Recovery-горизонт після кандидата, мс.</summary>
        public int CandidateRecoveryMs { get; set; }

        /// <summary>Кількість серій у кандидаті.</summary>
        public int CandidateSeriesCount { get; set; }

        /// <summary>Скільки випадкових related-кандидатів додавати.</summary>
        public int CandidateRandomCount { get; set; }

        /// <summary>Максимум станів з candidate-форками за ран (0 = без ліміту).</summary>
        public int CandidateMaxStates { get; set; }

        /// <summary>Кожні N ітерацій перевіряти candidate-стан.</summary>
        public int CandidateEveryNIterations { get; set; }

        /// <summary>Мінімальна стагнація для candidate-стана.</summary>
        public int CandidateMinStagnation { get; set; }

        /// <summary>
        /// Мінімальний інтервал між candidate-станами, мс. Дозволяє знімати
        /// пізній стан, а не першу стагнацію на старті.
        /// </summary>
        public int CandidateMinIntervalMs { get; set; }

        /// <summary>Сумарний бюджет часу на candidate-форки за ран, мс.</summary>
        public int CandidateMaxMilliseconds { get; set; }

        /// <summary>Яку лінію пулу знімати: best/worst/random/all.</summary>
        public string CandidateSource { get; set; }

        /// <summary>
        /// Які стратегії кандидатів генерувати:
        /// targeted_lns,exact_sub,rule_family,multi_hotspot,random_related.
        /// Порожньо = всі.
        /// </summary>
        public string CandidateStrategySet { get; set; }

        /// <summary>Максимум вузлів exact-sub DFS на кандидата.</summary>
        public int CandidateExactMaxNodes { get; set; }

        // ── OP:13 Simultaneous Cluster Ruin-and-Repair & Contextual Meta-Controller ──

        /// <summary>Мінімальна кількість серій у кластерному руйнуванні OP:13 (2..12, типово 3).</summary>
        public int ClusterRuinMinClasses { get; set; }

        /// <summary>Максимальна кількість серій у кластерному руйнуванні OP:13 (ClusterRuinMinClasses..16, типово 7).</summary>
        public int ClusterRuinMaxClasses { get; set; }

        /// <summary>Кількість незалежних спроб кластерного руйнування за виклик OP:13 (1..12, типово 2).</summary>
        public int ClusterRuinAttempts { get; set; }

        /// <summary>Максимум кандидат-доменів на серію під час ремонту OP:13 (8..128, типово 32).</summary>
        public int ClusterRuinCandCap { get; set; }

        /// <summary>Увімкнути онлайн-контекстний контролер портфеля операторів (Discounted Contextual LinUCB, типово false).</summary>
        public bool MetaControllerEnabled { get; set; }

        /// <summary>Фактор забування γ для ContextualMetaController (0.80..1.0, типово 0.96).</summary>
        public double MetaControllerGamma { get; set; }

        /// <summary>Коефіцієнт UCB-дослідження β для ContextualMetaController (0.0..3.0, типово 0.35).</summary>
        public double MetaControllerBeta { get; set; }

        /// <summary>Ступінь нормування на час виконання ms^α в ContextualMetaController (0.0..1.0, типово 0.50).</summary>
        public double MetaControllerCostAlpha { get; set; }

        /// <summary>Режим немонотонного прийняття для проходження бар'єрів: ""/"none", "lahc", "gd", "gd_lahc" (типово "").</summary>
        public string BarrierAcceptanceMode { get; set; } = "";

        /// <summary>
        /// OP:19 JEPA-guided coupled multi-clique LNS: "none" (типово) | "random" (чесний
        /// контроль: випадковий неперетинний партнер) | "jepa" (партнер і пара кластерів
        /// ранжуються латентною моделлю). Дефолт "none" → оператор не існує для базового ГА.
        /// </summary>
        public string ItcMultiCliqueMode { get; set; } = "none";

        /// <summary>Період виклику OP:19 у головному циклі (типово 72; рідко, щоб ~90 % швидкості ga_base лишалось цілим).</summary>
        public int ItcMultiCliquePeriod { get; set; } = 72;

        /// <summary>Бюджет одного виклику OP:19 у мс (типово 25).</summary>
        public int ItcMultiCliqueBudgetMs { get; set; } = 25;

        /// <summary>Стеля об'єднаного набору U = C1 ∪ C2 + замикання (HardSync/HardSameRoom), типово 18.</summary>
        public int ItcMultiCliqueMaxUnion { get; set; } = 18;

        /// <summary>Довжина історії LAHC у кроках (5..500, типово 50).</summary>
        public int BarrierHistoryLength { get; set; } = 50;

        /// <summary>Поріг стагнації для активації або reheat бар'єрного пошуку (1..500, типово 20).</summary>
        public int BarrierStagnationTrigger { get; set; } = 20;

        /// <summary>Максимальна довжина екскурсії нижче bestEstimate перед відкатом до best (10..2000, типово 120).</summary>
        public int BarrierEscapeHorizon { get; set; } = 120;

        /// <summary>Жорстка межа тимчасового погіршення (0 = адаптивно за EMA |delta|; 0..1000000, типово 0).</summary>
        public int BarrierMaxDrop { get; set; }

        /// <summary>Множник адаптивної глибини бар'єра поверх EMA |delta| (0.25..20.0, типово 3.0).</summary>
        public double BarrierDropScale { get; set; } = 3.0;

        /// <summary>Швидкість підйому рівня води Great Deluge до bestEstimate (0.001..0.25, типово 0.02).</summary>
        public double BarrierGdRiseRate { get; set; } = 0.02;

        /// <summary>Увімкнути Conflict-Based Statistics (CBS) теплову карту блокувальників у стилі UniTime (типово false).</summary>
        public bool ConflictMemoryEnabled { get; set; }

        /// <summary>Фактор згасання ваг CBS раз на 50 ітерацій (0.80..1.0, типово 0.985).</summary>
        public double ConflictMemoryDecay { get; set; } = 0.985;

        /// <summary>Увімкнути руку узгодженого руйнування когорти за дисципліною в OP:13 (типово false).</summary>
        public bool ClusterRuinCohortEnabled { get; set; }

        /// <summary>Максимальний розмір когорти дисципліни у ruin_cohort OP:13 (4..24, типово 16).</summary>
        public int ClusterRuinCohortMaxClasses { get; set; } = 16;

        /// <summary>Вага латентної навігації JEPA при виборі проміжного бар'єрного ходу (0.0..5.0, типово 0.50).</summary>
        public double LatentBarrierWeight { get; set; } = 0.50;


        public AlgorithmParams(Dictionary<string,string> parameters)
        {
            // встановлюємо значення параметрів з словника
            ResultsCount = parameters.ContainsKey("ResultsCount") ? int.Parse(parameters["ResultsCount"]) : 1;
            MaxIterations = parameters.ContainsKey("MaxIterations") ? int.Parse(parameters["MaxIterations"]) : 1000;
            TimeoutInSeconds = parameters.ContainsKey("TimeoutInSeconds") ? int.Parse(parameters["TimeoutInSeconds"]) : 60;
            SlotsTopK = parameters.ContainsKey("SlotsTopK") ? int.Parse(parameters["SlotsTopK"]) : 1;
            DomainsTopK = parameters.ContainsKey("DomainsTopK") ? int.Parse(parameters["DomainsTopK"]) : 1;
            SlotsTemperature = parameters.ContainsKey("SlotsTemperature") ? double.Parse(parameters["SlotsTemperature"], CultureInfo.InvariantCulture) : 1;
            DomainsTemperature = parameters.ContainsKey("DomainsTemperature") ? double.Parse(parameters["DomainsTemperature"], CultureInfo.InvariantCulture) : 1;
            SeedSchedule = parameters.ContainsKey("SeedSchedule") ? parameters["SeedSchedule"] : null;
            MutationDiagnostics = parameters.ContainsKey("MutationDiagnostics") && parameters["MutationDiagnostics"] == "1";
            ExtraItcOperators = parameters.ContainsKey("ExtraItcOperators") ? int.Parse(parameters["ExtraItcOperators"]) : 0;
            EvictChainMaxClasses = parameters.ContainsKey("EvictChainMaxClasses") ? int.Parse(parameters["EvictChainMaxClasses"]) : 8;
            Adapter = parameters.ContainsKey("Adapter") ? parameters["Adapter"] : "series";
            EvictChainNodeCap = parameters.ContainsKey("EvictChainNodeCap") ? int.Parse(parameters["EvictChainNodeCap"]) : 400;
            EvictChainAttempts = parameters.ContainsKey("EvictChainAttempts") ? int.Parse(parameters["EvictChainAttempts"]) : 4;
            EvictChainTopologyHeuristic = parameters.ContainsKey("EvictChainTopologyHeuristic") && bool.Parse(parameters["EvictChainTopologyHeuristic"]);
            MoveLogEnabled = parameters.ContainsKey("MoveLogEnabled") && bool.Parse(parameters["MoveLogEnabled"]);
            MoveLogFile = parameters.ContainsKey("MoveLogFile") ? parameters["MoveLogFile"] : null;
            MoveLogEveryNIterations = parameters.ContainsKey("MoveLogEveryNIterations")
                ? Math.Max(1, int.Parse(parameters["MoveLogEveryNIterations"]))
                : 5;
            MoveLogMaxGroups = parameters.ContainsKey("MoveLogMaxGroups")
                ? Math.Max(1, int.Parse(parameters["MoveLogMaxGroups"]))
                : 500;
            MoveLogMaxCandidates = parameters.ContainsKey("MoveLogMaxCandidates")
                ? Math.Clamp(int.Parse(parameters["MoveLogMaxCandidates"]), 1, 32)
                : 8;
            MoveLogComputeDelta2 = !parameters.ContainsKey("MoveLogComputeDelta2")
                || bool.Parse(parameters["MoveLogComputeDelta2"]);
            MoveJevJepaEnabled = parameters.ContainsKey("MoveJevJepaEnabled") && bool.Parse(parameters["MoveJevJepaEnabled"]);
            MoveJevJepaModelFile = parameters.ContainsKey("MoveJevJepaModelFile") ? parameters["MoveJevJepaModelFile"] : null;
            MoveJevJepaMaxCandidates = parameters.ContainsKey("MoveJevJepaMaxCandidates")
                ? Math.Clamp(int.Parse(parameters["MoveJevJepaMaxCandidates"]), 2, 32)
                : 12;
            MoveJevJepaTopK = parameters.ContainsKey("MoveJevJepaTopK")
                ? Math.Clamp(int.Parse(parameters["MoveJevJepaTopK"]), 1, 8)
                : 3;
            MoveJevJepaUseDelta12 = parameters.ContainsKey("MoveJevJepaUseDelta12") && bool.Parse(parameters["MoveJevJepaUseDelta12"]);
            EvictChainSingleClone = parameters.ContainsKey("EvictChainSingleClone") && bool.Parse(parameters["EvictChainSingleClone"]);
            MoveJevJepaPortfolioEnabled = parameters.ContainsKey("MoveJevJepaPortfolioEnabled") && bool.Parse(parameters["MoveJevJepaPortfolioEnabled"]);
            MoveJevJepaPortfolioSeries = parameters.ContainsKey("MoveJevJepaPortfolioSeries")
                ? Math.Clamp(int.Parse(parameters["MoveJevJepaPortfolioSeries"]), 2, 24)
                : 8;
            MoveJevJepaGlobalTopK = parameters.ContainsKey("MoveJevJepaGlobalTopK")
                ? Math.Clamp(int.Parse(parameters["MoveJevJepaGlobalTopK"]), 1, 12)
                : 3;
            MoveJevJepaCostPenalty = parameters.ContainsKey("MoveJevJepaCostPenalty")
                ? Math.Clamp(double.Parse(parameters["MoveJevJepaCostPenalty"], CultureInfo.InvariantCulture), 0.0, 5.0)
                : 0.35;
            MoveJevJepaSkipThreshold = parameters.ContainsKey("MoveJevJepaSkipThreshold")
                ? double.Parse(parameters["MoveJevJepaSkipThreshold"], CultureInfo.InvariantCulture)
                : -1e9;
            MoveJevJepaAdaptiveTopK = parameters.ContainsKey("MoveJevJepaAdaptiveTopK") && bool.Parse(parameters["MoveJevJepaAdaptiveTopK"]);
            MoveJevJepaMaxGlobalTopK = parameters.ContainsKey("MoveJevJepaMaxGlobalTopK")
                ? Math.Clamp(int.Parse(parameters["MoveJevJepaMaxGlobalTopK"]), 1, 16)
                : 10;
            MoveJevJepaOnlineAdapterEnabled = parameters.ContainsKey("MoveJevJepaOnlineAdapterEnabled") && bool.Parse(parameters["MoveJevJepaOnlineAdapterEnabled"]);
            MoveJevJepaTtaForgetting = parameters.ContainsKey("MoveJevJepaTtaForgetting")
                ? Math.Clamp(double.Parse(parameters["MoveJevJepaTtaForgetting"], CultureInfo.InvariantCulture), 0.90, 1.0)
                : 0.995;
            MoveJevJepaTtaUcbBeta = parameters.ContainsKey("MoveJevJepaTtaUcbBeta")
                ? Math.Clamp(double.Parse(parameters["MoveJevJepaTtaUcbBeta"], CultureInfo.InvariantCulture), 0.0, 2.0)
                : 0.25;
            MoveJevJepaTtaReg = parameters.ContainsKey("MoveJevJepaTtaReg")
                ? Math.Clamp(double.Parse(parameters["MoveJevJepaTtaReg"], CultureInfo.InvariantCulture), 0.1, 1000.0)
                : 10.0;
            MoveJevJepaTunnelEnabled = parameters.ContainsKey("MoveJevJepaTunnelEnabled") && bool.Parse(parameters["MoveJevJepaTunnelEnabled"]);
            MoveJevJepaTunnelMinStagnation = parameters.ContainsKey("MoveJevJepaTunnelMinStagnation")
                ? Math.Clamp(int.Parse(parameters["MoveJevJepaTunnelMinStagnation"]), 0, 1000)
                : 8;
            MoveJevJepaTunnelMaxFollowUps = parameters.ContainsKey("MoveJevJepaTunnelMaxFollowUps")
                ? Math.Clamp(int.Parse(parameters["MoveJevJepaTunnelMaxFollowUps"]), 1, 8)
                : 3;
            MoveJevJepaTunnelMinNetPred = parameters.ContainsKey("MoveJevJepaTunnelMinNetPred")
                ? Math.Clamp(double.Parse(parameters["MoveJevJepaTunnelMinNetPred"], CultureInfo.InvariantCulture), -5.0, 5.0)
                : 0.05;
            MoveJevJepaLatentIlsEnabled = parameters.ContainsKey("MoveJevJepaLatentIlsEnabled") && bool.Parse(parameters["MoveJevJepaLatentIlsEnabled"]);
            MoveJevJepaLatentIlsCandidates = parameters.ContainsKey("MoveJevJepaLatentIlsCandidates")
                ? Math.Clamp(int.Parse(parameters["MoveJevJepaLatentIlsCandidates"]), 2, 24)
                : 8;
            MoveJevJepaLatentIlsEscapeWeight = parameters.ContainsKey("MoveJevJepaLatentIlsEscapeWeight")
                ? Math.Clamp(double.Parse(parameters["MoveJevJepaLatentIlsEscapeWeight"], CultureInfo.InvariantCulture), 0.0, 10.0)
                : 1.0;
            MoveJevJepaLatentIlsUnlockWeight = parameters.ContainsKey("MoveJevJepaLatentIlsUnlockWeight")
                ? Math.Clamp(double.Parse(parameters["MoveJevJepaLatentIlsUnlockWeight"], CultureInfo.InvariantCulture), 0.0, 10.0)
                : 0.75;
            MoveJevJepaLatentIlsTabuWeight = parameters.ContainsKey("MoveJevJepaLatentIlsTabuWeight")
                ? Math.Clamp(double.Parse(parameters["MoveJevJepaLatentIlsTabuWeight"], CultureInfo.InvariantCulture), 0.0, 10.0)
                : 1.5;
            MoveJevJepaAutoGate = parameters.ContainsKey("MoveJevJepaAutoGate") && bool.Parse(parameters["MoveJevJepaAutoGate"]);
            MoveJevJepaLatentIlsMinStagnation = parameters.ContainsKey("MoveJevJepaLatentIlsMinStagnation")
                ? Math.Clamp(int.Parse(parameters["MoveJevJepaLatentIlsMinStagnation"]), 0, 1000)
                : 40;
            MoveJevJepaSlotValueHeatEnabled = parameters.ContainsKey("MoveJevJepaSlotValueHeatEnabled") && bool.Parse(parameters["MoveJevJepaSlotValueHeatEnabled"]);
            MoveJevJepaSeriesMemoryEnabled = parameters.ContainsKey("MoveJevJepaSeriesMemoryEnabled") && bool.Parse(parameters["MoveJevJepaSeriesMemoryEnabled"]);
            MoveJevJepaSkipOp11 = parameters.ContainsKey("MoveJevJepaSkipOp11") && bool.Parse(parameters["MoveJevJepaSkipOp11"]);
            MoveJevJepaStrictPosTta = parameters.ContainsKey("MoveJevJepaStrictPosTta") && bool.Parse(parameters["MoveJevJepaStrictPosTta"]);

            GeneticIterations = parameters.ContainsKey("GeneticIterations") ? int.Parse(parameters["GeneticIterations"]) : 100;
            InitialPopulationSize = parameters.ContainsKey("InitialPopulationSize")
                ? int.Parse(parameters["InitialPopulationSize"])
                : Math.Max(1, ResultsCount);
            HgtBlockCount = parameters.ContainsKey("HgtBlockCount")
                ? int.Parse(parameters["HgtBlockCount"])
                : 1;
            HgtAttempts = parameters.ContainsKey("HgtAttempts")
                ? int.Parse(parameters["HgtAttempts"])
                : 1;
            KickAfterStagnation = parameters.ContainsKey("KickAfterStagnation")
                ? int.Parse(parameters["KickAfterStagnation"])
                : 6;
            KickSeriesCount = parameters.ContainsKey("KickSeriesCount")
                ? int.Parse(parameters["KickSeriesCount"])
                : 2;
            KickLocalIterations = parameters.ContainsKey("KickLocalIterations")
                ? int.Parse(parameters["KickLocalIterations"])
                : 8;
            KickBranches = parameters.ContainsKey("KickBranches")
                ? int.Parse(parameters["KickBranches"])
                : 0;
            KickTimeoutInSeconds = parameters.ContainsKey("KickTimeoutInSeconds")
                ? int.Parse(parameters["KickTimeoutInSeconds"])
                : 20;
            PopulationBranches = parameters.ContainsKey("PopulationBranches")
                ? int.Parse(parameters["PopulationBranches"])
                : 1;
            PopulationBranchIterations = parameters.ContainsKey("PopulationBranchIterations")
                ? int.Parse(parameters["PopulationBranchIterations"])
                : 25;
            DeltaTransferIterations = parameters.ContainsKey("DeltaTransferIterations")
                ? int.Parse(parameters["DeltaTransferIterations"])
                : PopulationBranchIterations;
            MaxParallelBranches = parameters.ContainsKey("MaxParallelBranches")
                ? int.Parse(parameters["MaxParallelBranches"])
                : 1;
            IntraBranchPopulationSize = parameters.ContainsKey("IntraBranchPopulationSize")
                ? int.Parse(parameters["IntraBranchPopulationSize"])
                : 1;
            OperationAttemptsPerIteration = parameters.ContainsKey("OperationAttemptsPerIteration")
                ? int.Parse(parameters["OperationAttemptsPerIteration"])
                : 1;
            MutationTournamentAttempts = parameters.ContainsKey("MutationTournamentAttempts")
                ? int.Parse(parameters["MutationTournamentAttempts"])
                : 3;
            MutationDomainCandidates = parameters.ContainsKey("MutationDomainCandidates")
                ? int.Parse(parameters["MutationDomainCandidates"])
                : 8;
            AdaptiveOperationPortfolio = parameters.ContainsKey("AdaptiveOperationPortfolio")
                ? bool.Parse(parameters["AdaptiveOperationPortfolio"])
                : true;
            PopulationBranchMinimumScoreRatio = parameters.ContainsKey("PopulationBranchMinimumScoreRatio")
                ? double.Parse(parameters["PopulationBranchMinimumScoreRatio"], CultureInfo.InvariantCulture)
                : 0.85;
            PopulationBranchStagnationLimit = parameters.ContainsKey("PopulationBranchStagnationLimit")
                ? int.Parse(parameters["PopulationBranchStagnationLimit"])
                : 8;
            DestroyRepairSeriesCount = parameters.ContainsKey("DestroyRepairSeriesCount")
                ? int.Parse(parameters["DestroyRepairSeriesCount"])
                : 2;
            DestroyRepairMaxMilliseconds = parameters.ContainsKey("DestroyRepairMaxMilliseconds")
                ? int.Parse(parameters["DestroyRepairMaxMilliseconds"])
                : 300;
            DestroyRepairMaxAcceptedLoss = parameters.ContainsKey("DestroyRepairMaxAcceptedLoss")
                ? int.Parse(parameters["DestroyRepairMaxAcceptedLoss"])
                : 1000;
            DestroyRepairAttempts = parameters.ContainsKey("DestroyRepairAttempts")
                ? int.Parse(parameters["DestroyRepairAttempts"])
                : 3;
            DestroyRepairRelocalIterations = parameters.ContainsKey("DestroyRepairRelocalIterations")
                ? int.Parse(parameters["DestroyRepairRelocalIterations"])
                : 0;

            IlsStagnationLimit = parameters.ContainsKey("IlsStagnationLimit")
                ? int.Parse(parameters["IlsStagnationLimit"])
                : 12;
            IlsRepairIterations = parameters.ContainsKey("IlsRepairIterations")
                ? int.Parse(parameters["IlsRepairIterations"])
                : 20;
            IlsKickSeriesCount = parameters.ContainsKey("IlsKickSeriesCount")
                ? int.Parse(parameters["IlsKickSeriesCount"])
                : 2;
            IlsChainKickLoss = parameters.ContainsKey("IlsChainKickLoss")
                ? int.Parse(parameters["IlsChainKickLoss"])
                : 0;
            IlsChainKickMoves = parameters.ContainsKey("IlsChainKickMoves")
                ? int.Parse(parameters["IlsChainKickMoves"])
                : 1;
            ChainDirected = parameters.ContainsKey("ChainDirected")
                ? bool.Parse(parameters["ChainDirected"])
                : true;
            HgtInterval = parameters.ContainsKey("HgtInterval")
                ? int.Parse(parameters["HgtInterval"])
                : 0;
            ParallelLineages = parameters.ContainsKey("ParallelLineages")
                ? int.Parse(parameters["ParallelLineages"])
                : 0;

            CheapEvaluation = parameters.ContainsKey("CheapEvaluation") ? bool.Parse(parameters["CheapEvaluation"]) : false;
            ItcMetaFile = parameters.TryGetValue("ItcMetaFile", out var itcMeta) ? itcMeta.Trim() : string.Empty;
            ItcJointRoomEnabled = !parameters.TryGetValue("ItcJointRoomEnabled", out var itcJr) || bool.Parse(itcJr);
            ItcMacroLnsPeriod = parameters.TryGetValue("ItcMacroLnsPeriod", out var lnsPer)
                ? Math.Clamp(int.Parse(lnsPer), 1, 1000)
                : 36;
            ItcMacroLnsTraceFile = parameters.TryGetValue("ItcMacroLnsTraceFile", out var lnsTrace)
                ? lnsTrace.Trim()
                : string.Empty;
            BasinDiagFile = parameters.TryGetValue("BasinDiagFile", out var basinDiag)
                ? basinDiag.Trim()
                : string.Empty;
            ItcBasinEscapeMode = parameters.TryGetValue("ItcBasinEscapeMode", out var escMode)
                ? escMode.Trim().ToLowerInvariant()
                : "none";
            ItcBasinEscapePeriod = parameters.TryGetValue("ItcBasinEscapePeriod", out var escPer)
                ? Math.Clamp(int.Parse(escPer), 1, 1000)
                : 6;
            ItcBasinEscapeClusterSize = parameters.TryGetValue("ItcBasinEscapeClusterSize", out var escK)
                ? Math.Clamp(int.Parse(escK), 2, 12)
                : 6;
            ItcJepaRuinEnabled = parameters.ContainsKey("ItcJepaRuinEnabled")
                && bool.Parse(parameters["ItcJepaRuinEnabled"]);
            ItcJepaRuinSkipThreshold = parameters.TryGetValue("ItcJepaRuinSkipThreshold", out var jrTau)
                ? Math.Clamp(double.Parse(jrTau, System.Globalization.CultureInfo.InvariantCulture), 0.0, 1.0)
                : 0.15;
            ItcJepaRuinBeta = parameters.TryGetValue("ItcJepaRuinBeta", out var jrBeta)
                ? Math.Clamp(double.Parse(jrBeta, System.Globalization.CultureInfo.InvariantCulture), 0.0, 5.0)
                : 0.5;
            ItcJepaRuinAutoThrottle = !parameters.TryGetValue("ItcJepaRuinAutoThrottle", out var jrThrottle)
                || !bool.TryParse(jrThrottle, out var jrThrottleOn)
                || jrThrottleOn;
            AcaTimeJepaRuinEnabled = parameters.TryGetValue("AcaTimeJepaRuinEnabled", out var acJepa)
                && bool.TryParse(acJepa, out var acJepaOn) && acJepaOn;
            AcaTimeJepaRuinAutoThrottle = !parameters.TryGetValue("AcaTimeJepaRuinAutoThrottle", out var acThrottle)
                || !bool.TryParse(acThrottle, out var acThrottleOn)
                || acThrottleOn;
            JevJepaMetaEnabled = parameters.TryGetValue("JevJepaMetaEnabled", out var jjMeta)
                && bool.TryParse(jjMeta, out var jjMetaOn) && jjMetaOn;
            UcbMetaBanditEnabled = parameters.TryGetValue("UcbMetaBanditEnabled", out var ucbMeta)
                && bool.TryParse(ucbMeta, out var ucbMetaOn) && ucbMetaOn;
            JevJepaMetaFixedRotation = parameters.TryGetValue("JevJepaMetaFixedRotation", out var jjRot)
                && bool.TryParse(jjRot, out var jjRotOn) && jjRotOn;
            ItcBasinEscapeBeta = parameters.TryGetValue("ItcBasinEscapeBeta", out var escBeta)
                ? Math.Clamp(double.Parse(escBeta, System.Globalization.CultureInfo.InvariantCulture), 0.0, 5.0)
                : 0.5;
            ItcMacroLnsMaxProgressFrac = parameters.TryGetValue("ItcMacroLnsMaxProgressFrac", out var lnsMaxPf)
                ? Math.Clamp(double.Parse(lnsMaxPf, System.Globalization.CultureInfo.InvariantCulture), 0.0, 1.0)
                : 0.0;
            ItcMacroLnsAdaptiveBackoff = parameters.ContainsKey("ItcMacroLnsAdaptiveBackoff")
                && bool.Parse(parameters["ItcMacroLnsAdaptiveBackoff"]);
            ItcRoomPolishPeriod = parameters.TryGetValue("ItcRoomPolishPeriod", out var rpPer)
                ? Math.Clamp(int.Parse(rpPer), 0, 100000)
                : 0;
            ItcRoomPolishMaxClasses = parameters.TryGetValue("ItcRoomPolishMaxClasses", out var rpMax)
                ? Math.Clamp(int.Parse(rpMax), 1, 4096)
                : 96;
            ItcRoomPolishBudgetMs = parameters.TryGetValue("ItcRoomPolishBudgetMs", out var rpMs)
                ? Math.Clamp(long.Parse(rpMs), 0, 60000)
                : 5;
            ItcTimeSwapEnabled = parameters.ContainsKey("ItcTimeSwapEnabled")
                && bool.Parse(parameters["ItcTimeSwapEnabled"]);
            ItcTimeSwapPeriod = parameters.TryGetValue("ItcTimeSwapPeriod", out var tsPer)
                ? Math.Clamp(int.Parse(tsPer), 0, 100000)
                : 4;
            ItcTimeSwapBudgetMs = parameters.TryGetValue("ItcTimeSwapBudgetMs", out var tsMs)
                ? Math.Clamp(long.Parse(tsMs), 1, 60000)
                : 15;
            ItcTimeSwapHotClasses = parameters.TryGetValue("ItcTimeSwapHotClasses", out var tsHot)
                ? Math.Clamp(int.Parse(tsHot), 1, 256)
                : 8;
            ItcTimeSwapCandLimit = parameters.TryGetValue("ItcTimeSwapCandLimit", out var tsCand)
                ? Math.Clamp(int.Parse(tsCand), 1, 4096)
                : 48;
            ItcTimeSwapNeutralMinStagnation = parameters.TryGetValue("ItcTimeSwapNeutralMinStagnation", out var tsNeutral)
                ? Math.Clamp(int.Parse(tsNeutral), 0, 100000)
                : 10;
            ItcPlateauAcceptEnabled = parameters.ContainsKey("ItcPlateauAcceptEnabled")
                && bool.Parse(parameters["ItcPlateauAcceptEnabled"]);
            ItcPlateauSlackStart = parameters.TryGetValue("ItcPlateauSlackStart", out var plSlack)
                ? Math.Clamp(int.Parse(plSlack), 0, 10_000_000)
                : 150;
            ItcPlateauNeutralAlways = !parameters.TryGetValue("ItcPlateauNeutralAlways", out var plNeu)
                || bool.Parse(plNeu);
            ItcPlateauCoolFrac = parameters.TryGetValue("ItcPlateauCoolFrac", out var plCool)
                ? Math.Clamp(double.Parse(plCool, System.Globalization.CultureInfo.InvariantCulture), 0.0, 1.0)
                : 0.8;
            ItcPlateauStagnationTrigger = parameters.TryGetValue("ItcPlateauStagnationTrigger", out var plStag)
                ? Math.Clamp(int.Parse(plStag), 0, 1_000_000)
                : 0;
            ItcPlateauReheatAfter = parameters.TryGetValue("ItcPlateauReheatAfter", out var plReheat)
                ? Math.Clamp(int.Parse(plReheat), 1, 1_000_000)
                : 2000;
            ItcDiversifyEnabled = parameters.ContainsKey("ItcDiversifyEnabled")
                && bool.Parse(parameters["ItcDiversifyEnabled"]);
            ItcRuinRecreateEnabled = parameters.ContainsKey("ItcRuinRecreateEnabled")
                && bool.Parse(parameters["ItcRuinRecreateEnabled"]);
            ItcRuinRecreateMin = parameters.TryGetValue("ItcRuinRecreateMin", out var rrMin)
                ? Math.Clamp(int.Parse(rrMin), 1, 4096)
                : 6;
            ItcRuinRecreateMax = parameters.TryGetValue("ItcRuinRecreateMax", out var rrMax)
                ? Math.Clamp(int.Parse(rrMax), 1, 4096)
                : 12;
            ItcSkipUselessOps = parameters.ContainsKey("ItcSkipUselessOps")
                && bool.Parse(parameters["ItcSkipUselessOps"]);
            ItcUselessOpProbeCalls = parameters.TryGetValue("ItcUselessOpProbeCalls", out var uselessProbe)
                ? Math.Clamp(int.Parse(uselessProbe), 1, 100000)
                : 40;
            ItcSkipGenomeDelta = parameters.ContainsKey("ItcSkipGenomeDelta")
                && bool.Parse(parameters["ItcSkipGenomeDelta"]);
            ItcBudgetFromSearchStart = parameters.ContainsKey("ItcBudgetFromSearchStart")
                && bool.Parse(parameters["ItcBudgetFromSearchStart"]);
            ItcInitFastFill = parameters.ContainsKey("ItcInitFastFill")
                && bool.Parse(parameters["ItcInitFastFill"]);
            ItcInitBfsCap = parameters.TryGetValue("ItcInitBfsCap", out var bfsCap)
                ? Math.Clamp(int.Parse(bfsCap), 0, 100000)
                : 200;
            ItcInitRoomBudgetMs = parameters.TryGetValue("ItcInitRoomBudgetMs", out var roomBudget)
                ? Math.Clamp(int.Parse(roomBudget), 0, 600000)
                : 15000;
            ItcInitBudgetSeconds = parameters.TryGetValue("ItcInitBudgetSeconds", out var initSec)
                ? Math.Clamp(int.Parse(initSec), 0, 7200)
                : 300;
            ItcPeriodicFairDispatch = parameters.ContainsKey("ItcPeriodicFairDispatch")
                && bool.Parse(parameters["ItcPeriodicFairDispatch"]);
            ItcDeterministicEnabled = parameters.ContainsKey("ItcDeterministicEnabled")
                && bool.Parse(parameters["ItcDeterministicEnabled"]);
            ItcDeterministicWorkBudget = parameters.TryGetValue("ItcDeterministicWorkBudget", out var detWork)
                ? Math.Clamp(int.Parse(detWork), 1, 10_000_000)
                : 4000;
            ItcFeasibilityRepairEnabled = parameters.ContainsKey("ItcFeasibilityRepairEnabled")
                && bool.Parse(parameters["ItcFeasibilityRepairEnabled"]);
            ItcFeasibilityRepairPeriod = parameters.TryGetValue("ItcFeasibilityRepairPeriod", out var frPer)
                ? Math.Clamp(int.Parse(frPer), 0, 100000)
                : 3;
            ItcFeasibilityRepairBudgetMs = parameters.TryGetValue("ItcFeasibilityRepairBudgetMs", out var frMs)
                ? Math.Clamp(long.Parse(frMs), 1, 600000)
                : 40;
            ItcEvictBudgetMs = parameters.TryGetValue("ItcEvictBudgetMs", out var evMs)
                ? Math.Clamp(long.Parse(evMs), 0, 60000)
                : 8;
            FlatIndex = parameters.ContainsKey("FlatIndex") ? bool.Parse(parameters["FlatIndex"]) : false;
            FlatIndexPrecheck = parameters.ContainsKey("FlatIndexPrecheck") ? bool.Parse(parameters["FlatIndexPrecheck"]) : false;

            OnlyOperation = parameters.ContainsKey("OnlyOperation")
                ? int.Parse(parameters["OnlyOperation"])
                : -1;

            SnapshotEnabled = parameters.ContainsKey("SnapshotEnabled") && bool.Parse(parameters["SnapshotEnabled"]);
            SnapshotDirectory = parameters.ContainsKey("SnapshotDirectory") ? parameters["SnapshotDirectory"] : null;
            SnapshotRunId = parameters.ContainsKey("SnapshotRunId") ? parameters["SnapshotRunId"] : null;
            SnapshotEveryNIterations = parameters.ContainsKey("SnapshotEveryNIterations")
                ? Math.Max(1, int.Parse(parameters["SnapshotEveryNIterations"]))
                : 10;
            SnapshotMinStagnation = parameters.ContainsKey("SnapshotMinStagnation")
                ? Math.Max(0, int.Parse(parameters["SnapshotMinStagnation"]))
                : 5;
            SnapshotMaxStates = parameters.ContainsKey("SnapshotMaxStates")
                ? Math.Max(0, int.Parse(parameters["SnapshotMaxStates"]))
                : 20;
            CounterfactualEnabled = parameters.ContainsKey("CounterfactualEnabled") && bool.Parse(parameters["CounterfactualEnabled"]);
            CounterfactualSource = parameters.ContainsKey("CounterfactualSource") ? parameters["CounterfactualSource"] : "best";
            CounterfactualOps = parameters.ContainsKey("CounterfactualOps") ? parameters["CounterfactualOps"] : string.Empty;
            CounterfactualRepeats = parameters.ContainsKey("CounterfactualRepeats")
                ? Math.Max(1, int.Parse(parameters["CounterfactualRepeats"]))
                : 1;
            CounterfactualHorizon = parameters.ContainsKey("CounterfactualHorizon")
                ? Math.Max(0, int.Parse(parameters["CounterfactualHorizon"]))
                : 0;
            CounterfactualMaxMilliseconds = parameters.ContainsKey("CounterfactualMaxMilliseconds")
                ? Math.Max(0, int.Parse(parameters["CounterfactualMaxMilliseconds"]))
                : 60000;
            RandomSeed = parameters.ContainsKey("RandomSeed") ? int.Parse(parameters["RandomSeed"]) : 0;

            StrategicActionsEnabled = parameters.ContainsKey("StrategicActionsEnabled")
                && bool.Parse(parameters["StrategicActionsEnabled"]);
            StrategicActionSet = parameters.ContainsKey("StrategicActionSet")
                ? parameters["StrategicActionSet"]
                : "continue,repair,perturb,stop";
            StrategicActionBudgetMs = parameters.ContainsKey("StrategicActionBudgetMs")
                ? Math.Max(1, int.Parse(parameters["StrategicActionBudgetMs"]))
                : 1500;
            StrategicActionRepeats = parameters.ContainsKey("StrategicActionRepeats")
                ? Math.Max(1, int.Parse(parameters["StrategicActionRepeats"]))
                : 1;
            StrategicActionMaxStates = parameters.ContainsKey("StrategicActionMaxStates")
                ? Math.Max(0, int.Parse(parameters["StrategicActionMaxStates"]))
                : 20;
            StrategicActionEveryNIterations = parameters.ContainsKey("StrategicActionEveryNIterations")
                ? Math.Max(1, int.Parse(parameters["StrategicActionEveryNIterations"]))
                : 10;
            StrategicActionMinStagnation = parameters.ContainsKey("StrategicActionMinStagnation")
                ? Math.Max(0, int.Parse(parameters["StrategicActionMinStagnation"]))
                : 5;
            StrategicActionMinIntervalMs = parameters.ContainsKey("StrategicActionMinIntervalMs")
                ? Math.Max(0, int.Parse(parameters["StrategicActionMinIntervalMs"]))
                : 0;
            StrategicActionMaxMilliseconds = parameters.ContainsKey("StrategicActionMaxMilliseconds")
                ? Math.Max(0, int.Parse(parameters["StrategicActionMaxMilliseconds"]))
                : 120000;
            StrategicActionRecoveryMs = parameters.ContainsKey("StrategicActionRecoveryMs")
                ? Math.Max(0, int.Parse(parameters["StrategicActionRecoveryMs"]))
                : 0;
            StrategicActionSource = parameters.ContainsKey("StrategicActionSource")
                ? parameters["StrategicActionSource"]
                : "best";

            RuntimeControllerEnabled = parameters.ContainsKey("RuntimeControllerEnabled")
                && bool.Parse(parameters["RuntimeControllerEnabled"]);
            RuntimeControllerActionSet = parameters.ContainsKey("RuntimeControllerActionSet")
                ? parameters["RuntimeControllerActionSet"]
                : "targeted_lns,perturb,diversify";
            RuntimeControllerBudgetMs = parameters.ContainsKey("RuntimeControllerBudgetMs")
                ? Math.Max(1, int.Parse(parameters["RuntimeControllerBudgetMs"]))
                : 1000;
            RuntimeControllerRecoveryMs = parameters.ContainsKey("RuntimeControllerRecoveryMs")
                ? Math.Max(0, int.Parse(parameters["RuntimeControllerRecoveryMs"]))
                : 0;
            RuntimeControllerMaxCheckpoints = parameters.ContainsKey("RuntimeControllerMaxCheckpoints")
                ? Math.Max(0, int.Parse(parameters["RuntimeControllerMaxCheckpoints"]))
                : 3;
            RuntimeControllerEveryNIterations = parameters.ContainsKey("RuntimeControllerEveryNIterations")
                ? Math.Max(1, int.Parse(parameters["RuntimeControllerEveryNIterations"]))
                : 20;
            RuntimeControllerMinIntervalMs = parameters.ContainsKey("RuntimeControllerMinIntervalMs")
                ? Math.Max(0, int.Parse(parameters["RuntimeControllerMinIntervalMs"]))
                : 8000;
            RuntimeControllerMinStagnation = parameters.ContainsKey("RuntimeControllerMinStagnation")
                ? Math.Max(0, int.Parse(parameters["RuntimeControllerMinStagnation"]))
                : 6;
            RuntimeControllerMaxMilliseconds = parameters.ContainsKey("RuntimeControllerMaxMilliseconds")
                ? Math.Max(0, int.Parse(parameters["RuntimeControllerMaxMilliseconds"]))
                : 15000;
            RuntimeControllerMinGain = parameters.ContainsKey("RuntimeControllerMinGain")
                ? Math.Max(0, int.Parse(parameters["RuntimeControllerMinGain"]))
                : 1;
            RuntimeControllerPerturbLoss = parameters.ContainsKey("RuntimeControllerPerturbLoss")
                ? Math.Max(0, int.Parse(parameters["RuntimeControllerPerturbLoss"]))
                : 0;
            RuntimeControllerPerturbMoves = parameters.ContainsKey("RuntimeControllerPerturbMoves")
                ? Math.Max(0, int.Parse(parameters["RuntimeControllerPerturbMoves"]))
                : 0;
            RuntimeControllerMaxRecentReward = parameters.ContainsKey("RuntimeControllerMaxRecentReward")
                ? int.Parse(parameters["RuntimeControllerMaxRecentReward"])
                : -1;
            RuntimeControllerRecentRewardWindow = parameters.ContainsKey("RuntimeControllerRecentRewardWindow")
                ? Math.Max(1, int.Parse(parameters["RuntimeControllerRecentRewardWindow"]))
                : 12;

            CandidateCollectionEnabled = parameters.ContainsKey("CandidateCollectionEnabled")
                && bool.Parse(parameters["CandidateCollectionEnabled"]);
            CandidateMaxPerState = parameters.ContainsKey("CandidateMaxPerState")
                ? Math.Max(1, int.Parse(parameters["CandidateMaxPerState"]))
                : 10;
            CandidateBudgetMs = parameters.ContainsKey("CandidateBudgetMs")
                ? Math.Max(1, int.Parse(parameters["CandidateBudgetMs"]))
                : 500;
            CandidateRecoveryMs = parameters.ContainsKey("CandidateRecoveryMs")
                ? Math.Max(0, int.Parse(parameters["CandidateRecoveryMs"]))
                : 1500;
            CandidateSeriesCount = parameters.ContainsKey("CandidateSeriesCount")
                ? Math.Max(2, int.Parse(parameters["CandidateSeriesCount"]))
                : 6;
            CandidateRandomCount = parameters.ContainsKey("CandidateRandomCount")
                ? Math.Max(0, int.Parse(parameters["CandidateRandomCount"]))
                : 4;
            CandidateMaxStates = parameters.ContainsKey("CandidateMaxStates")
                ? Math.Max(0, int.Parse(parameters["CandidateMaxStates"]))
                : 6;
            CandidateEveryNIterations = parameters.ContainsKey("CandidateEveryNIterations")
                ? Math.Max(1, int.Parse(parameters["CandidateEveryNIterations"]))
                : 5;
            CandidateMinStagnation = parameters.ContainsKey("CandidateMinStagnation")
                ? Math.Max(0, int.Parse(parameters["CandidateMinStagnation"]))
                : 2;
            CandidateMinIntervalMs = parameters.ContainsKey("CandidateMinIntervalMs")
                ? Math.Max(0, int.Parse(parameters["CandidateMinIntervalMs"]))
                : 0;
            CandidateMaxMilliseconds = parameters.ContainsKey("CandidateMaxMilliseconds")
                ? Math.Max(0, int.Parse(parameters["CandidateMaxMilliseconds"]))
                : 120000;
            CandidateSource = parameters.ContainsKey("CandidateSource")
                ? parameters["CandidateSource"]
                : "best";
            CandidateStrategySet = parameters.ContainsKey("CandidateStrategySet")
                ? parameters["CandidateStrategySet"]
                : "";
            CandidateExactMaxNodes = parameters.ContainsKey("CandidateExactMaxNodes")
                ? Math.Max(100, int.Parse(parameters["CandidateExactMaxNodes"]))
                : 20000;

            TrajectoryEnabled = parameters.ContainsKey("TrajectoryEnabled")
                && bool.Parse(parameters["TrajectoryEnabled"]);
            TrajectoryFile = parameters.ContainsKey("TrajectoryFile")
                ? parameters["TrajectoryFile"]
                : null;
            TrajectoryEveryMs = parameters.ContainsKey("TrajectoryEveryMs")
                ? Math.Max(0, int.Parse(parameters["TrajectoryEveryMs"]))
                : 100;

            RestartEnabled = parameters.ContainsKey("RestartEnabled")
                && bool.Parse(parameters["RestartEnabled"]);
            RestartModelFile = parameters.ContainsKey("RestartModelFile")
                ? parameters["RestartModelFile"]
                : null;
            RestartProbeMs = parameters.ContainsKey("RestartProbeMs")
                ? Math.Max(0, int.Parse(parameters["RestartProbeMs"]))
                : 10000;
            RestartThreshold = parameters.ContainsKey("RestartThreshold")
                ? double.Parse(parameters["RestartThreshold"])
                : 0;

            ClusterRuinMinClasses = parameters.ContainsKey("ClusterRuinMinClasses")
                ? Math.Clamp(int.Parse(parameters["ClusterRuinMinClasses"], CultureInfo.InvariantCulture), 2, 12)
                : 3;
            ClusterRuinMaxClasses = parameters.ContainsKey("ClusterRuinMaxClasses")
                ? Math.Clamp(int.Parse(parameters["ClusterRuinMaxClasses"], CultureInfo.InvariantCulture), ClusterRuinMinClasses, 16)
                : Math.Max(ClusterRuinMinClasses, 7);
            ClusterRuinAttempts = parameters.ContainsKey("ClusterRuinAttempts")
                ? Math.Clamp(int.Parse(parameters["ClusterRuinAttempts"], CultureInfo.InvariantCulture), 1, 12)
                : 2;
            ClusterRuinCandCap = parameters.ContainsKey("ClusterRuinCandCap")
                ? Math.Clamp(int.Parse(parameters["ClusterRuinCandCap"], CultureInfo.InvariantCulture), 8, 128)
                : 32;
            MetaControllerEnabled = parameters.ContainsKey("MetaControllerEnabled")
                && bool.Parse(parameters["MetaControllerEnabled"]);
            MetaControllerGamma = parameters.ContainsKey("MetaControllerGamma")
                ? Math.Clamp(double.Parse(parameters["MetaControllerGamma"], CultureInfo.InvariantCulture), 0.80, 1.0)
                : 0.96;
            MetaControllerBeta = parameters.ContainsKey("MetaControllerBeta")
                ? Math.Clamp(double.Parse(parameters["MetaControllerBeta"], CultureInfo.InvariantCulture), 0.0, 3.0)
                : 0.35;
            MetaControllerCostAlpha = parameters.ContainsKey("MetaControllerCostAlpha")
                ? Math.Clamp(double.Parse(parameters["MetaControllerCostAlpha"], CultureInfo.InvariantCulture), 0.0, 1.0)
                : 0.50;

            int ReadClampedInt(string key, int def, int min, int max) =>
                parameters.TryGetValue(key, out var raw)
                    ? Math.Clamp(int.Parse(raw, CultureInfo.InvariantCulture), min, max)
                    : def;
            double ReadClampedDouble(string key, double def, double min, double max) =>
                parameters.TryGetValue(key, out var raw)
                    ? Math.Clamp(double.Parse(raw, CultureInfo.InvariantCulture), min, max)
                    : def;
            bool ReadBool(string key) =>
                parameters.TryGetValue(key, out var raw) && bool.Parse(raw);

            BarrierAcceptanceMode = parameters.TryGetValue("BarrierAcceptanceMode", out var bamRaw)
                ? bamRaw.Trim().ToLowerInvariant()
                : "";
            ItcMultiCliqueMode = parameters.TryGetValue("ItcMultiCliqueMode", out var mcModeRaw)
                ? mcModeRaw.Trim().ToLowerInvariant()
                : "none";
            if (ItcMultiCliqueMode is not ("none" or "random" or "jepa"))
                ItcMultiCliqueMode = "none";
            ItcMultiCliquePeriod = ReadClampedInt("ItcMultiCliquePeriod", 72, 1, 10_000);
            ItcMultiCliqueBudgetMs = ReadClampedInt("ItcMultiCliqueBudgetMs", 25, 1, 5_000);
            ItcMultiCliqueMaxUnion = ReadClampedInt("ItcMultiCliqueMaxUnion", 18, 4, 40);
            BarrierHistoryLength = ReadClampedInt("BarrierHistoryLength", 50, 5, 500);
            BarrierStagnationTrigger = ReadClampedInt("BarrierStagnationTrigger", 20, 1, 500);
            BarrierEscapeHorizon = ReadClampedInt("BarrierEscapeHorizon", 120, 10, 2000);
            BarrierMaxDrop = ReadClampedInt("BarrierMaxDrop", 0, 0, 1_000_000);
            BarrierDropScale = ReadClampedDouble("BarrierDropScale", 3.0, 0.25, 20.0);
            BarrierGdRiseRate = ReadClampedDouble("BarrierGdRiseRate", 0.02, 0.001, 0.25);
            ConflictMemoryEnabled = ReadBool("ConflictMemoryEnabled");
            ConflictMemoryDecay = ReadClampedDouble("ConflictMemoryDecay", 0.985, 0.80, 1.0);
            ClusterRuinCohortEnabled = ReadBool("ClusterRuinCohortEnabled");
            ClusterRuinCohortMaxClasses = ReadClampedInt("ClusterRuinCohortMaxClasses", 16, 4, 24);
            LatentBarrierWeight = ReadClampedDouble("LatentBarrierWeight", 0.50, 0.0, 5.0);

        }

    }

}
