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

        }

    }

}
