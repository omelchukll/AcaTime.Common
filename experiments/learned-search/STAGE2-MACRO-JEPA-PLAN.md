# Stage 2 Handoff Plan: `Macro-JEPA` поверх `OP:14` Coupled-Cluster Macro-LNS

Останнє оновлення: `2026-12-03`  
Гілка: `learned-decision-models`

Цей документ фіксує **верифікований стан Етапу 1** (`ItcIncrementalEvaluator` + `OP:14` Coupled-Cluster Macro-LNS + точний інкрементальний відкат у `OP:9..14`) і задає **чіткий план переходу до Етапу 2 (`Macro-JEPA`)** для продовження роботи (зокрема в новій сесії або з іншою моделлю на кшталт DeepSeek) без втрати контексту.

---

## 1. Верифікований бейзлайн Етапу 1 (2026-12-03)

Умови прогону:
- Скрипт: `experiments/learned-search/ab_ga_jev_jepa.sh`
- Папка результатів: `experiments/learned-search/data/ab-itcinc-lns-60s/`
- Конфігурація: `TIMEOUT=60`, `SEEDS="1 2 3"`, `ARMS="ga_base_itcinc ga_lns_itcinc"`, `DATASETS="tg-fal17 tg-spr18"`
- Живлення: `AC Power`, `lowpowermode=0` (`EXPECTED_LPM=0`), без фонового CPU-навантаження.
- Білд і тести перед прогоном: `dotnet test AcaTime.Algorithm.Genetic.Tests/AcaTime.Algorithm.Genetic.Tests.csproj -c Release --verbosity minimal` (`82/82` passed), `dotnet build itc2019-benchmark/runner/AcaTime.ItcRunner.csproj -c Release -v minimal` (`0 Warning(s), 0 Error(s)`).

### Результати A/B (`ga_base_itcinc` vs `ga_lns_itcinc`, 60 с × 3 сіди)

| Датасет | Arm | Direct `score.py` (s1 / s2 / s3) | Direct Mean | `+roomopt` (s1 / s2 / s3) | `+roomopt` Mean | UniTime 2h (avg / best) |
|---|---|---|---:|---|---:|---|
| **`tg-fal17`** | `ga_base_itcinc` | `6,964` / `6,974` / `6,980` | `6,972.67` | `6,935` / `6,924` / `7,040` | `6,966.33` | `6,600` / `5,800` |
| **`tg-fal17`** | **`ga_lns_itcinc`** | **`6,433` / `6,396` / `6,329`** | **`6,386.00`** (`-586.67` / `-8.41%`) | **`6,443` / `6,346` / `6,329`** | **`6,372.67`** (`-593.67` / `-8.52%`) | `-214.00` direct / `-227.33` `+roomopt` vs avg |
| **`tg-spr18`** | `ga_base_itcinc` | `21,098` / `20,892` / `20,972` | `20,987.33` | `21,918` / `21,932` / `21,852` | `21,900.67` | `20,400` / `16,100` |
| **`tg-spr18`** | **`ga_lns_itcinc`** | **`20,488` / `20,178` / `19,826`** | **`20,164.00`** (`-823.33` / `-3.92%`) | **`20,328` / `20,968` / `19,166`** | **`20,154.00`** (`-1,746.67` / `-7.98%`) | `-236.00` direct / `-246.00` `+roomopt` vs avg |

### Аудит коректності та телеметрії (всі 12/12 прогонів)

- **Валідація `itc2019-benchmark/tools/score.py`**: `12/12` прогонів мають `feasible=True`, `hard_violations=0`, `n_violations=0`, `mixed=(0,0)`, `exact=True` (`1_000_000 - bestEst == score.py cost.total`).
- **`ITC-INC` і `ILS`**: `drifts=0`, `roomConf=0`, `ILS failed=0` на всіх `12/12` прогонах.
  - `tg-fal17`: `ILS ok = 4850 / 4628 / 4617` (`ga_base_itcinc`) і `3415 / 3480 / 3428` (`ga_lns_itcinc`); швидкість оцінки `15.26–16.94 us/est`.
  - `tg-spr18`: `ILS ok = 2998 / 3231 / 3092` (`ga_base_itcinc`) і `2638 / 2618 / 2190` (`ga_lns_itcinc`); швидкість оцінки `10.17–13.39 us/est`.
- **Телеметрія `OP:14` (`ITC-LNS`) у `ga_lns_itcinc`**:
  - `tg-fal17`:
    - `s1`: `calls=1240 wins(u=6 c=2 r=0) gain=888 vRej=1 ms=13891.2 (11.20ms/call)`
    - `s2`: `calls=1266 wins(u=11 c=1 r=0) gain=1142 vRej=5 ms=13402.9 (10.59ms/call)`
    - `s3`: `calls=1246 wins(u=8 c=4 r=1) gain=1034 vRej=0 ms=13559.6 (10.88ms/call)`
  - `tg-spr18`:
    - `s1`: `calls=965 wins(u=5 c=4 r=0) gain=1318 vRej=0 ms=9564.6 (9.91ms/call)`
    - `s2`: `calls=959 wins(u=6 c=4 r=0) gain=1340 vRej=0 ms=9965.0 (10.39ms/call)`
    - `s3`: `calls=803 wins(u=2 c=5 r=0) gain=2282 vRej=2 ms=9947.3 (12.39ms/call)`
- **Профіль решти ГА (`PROFILING ms:` за 60 с)**:
  - `validate=15155–22370 ms`, `clone=4852–7348 ms`, `unassign=2638–3806 ms`, `estimate=1555–4075 ms`.

### Ключове спостереження з телеметрії (чому далі потрібен `Macro-JEPA`)

1. **Економіка інференсу нарешті на боці нейромережі:** один виклик `OP:14` триває **`9.91–12.39 мс`** (~`16–23%` усього 60-секундного бюджету), тоді як компактна C# JEPA може оцінити `48–64` макро-кандидати за **`< 0.3 мс`** (~`30x` дешевше за саму спробу LNS). Для порівняння: на мікро-ходах (`10–17 мкс`) мережа була дорожчою за сам хід.
2. **Дуже низький hit-rate випадкового/регретного вибору:** лише **`7–13` перемог із `803–1,266` спроб (~`0.7–1.0%`)**; понад `99%` викликів `OP:14` повертають `reward=0`, витрачаючи `~10–14 с`.
3. **Mode 3 майже не спрацьовує без наведення:** `r` (Coupled-Hotspot Subproblem Ruin) дав лише `1` перемогу за `6` прогонів, тоді як вдалі запуски Mode 1 (`u`) і Mode 2 (`c`) дають стрибки по `+140 .. +760` за один макро-хід.
4. **Додатковий потенціал кімнат на `tg-spr18`:** на `tg-spr18 s3` `ga_lns_itcinc` дав `19,826` напряму з C#, але постоптимізатор `+roomopt` знизив це до **`19,166`** (`-660` за рахунок кімнат і `dist`), тоді як на `s2` `+roomopt` погіршив з `20,178` до `20,968`. Отже, краща внутрішньопошукова оптимізація `SameRoom`/кімнат у C# здатна давати додатковий виграш без втрат на інших сідах.

---

## 2. Мапа архітектури та ключових файлів

### Основні C# файли

- `Acatime.Algorithm.Genetic/Services/CheapEval/ItcIncrementalEvaluator.cs`
  - Модель ITC і швидка інкрементальна оцінка (`ItcProblemModel`, `ProcessDirty`, `PlaceClassState`, `RemoveClassState`, `IsPairViolated`, `AssignInitialRooms`).
  - Жорсткі обмеження: `HardNonRoomPairsOfClass` (включаючи `SameAttendees`), `GetMinTravelBetween`, `IsHardPairTimeConflict`, `IsPairViolatedTime`, `AreHardPairCompatibleTwo`, `AreHardTimePairsSatisfied`, `CountHardTimeBlockers`.
  - Точний стан/відкат для LNS і мутацій: `CurrentRoomConflicts`, `CurrentHardViolations`, `CaptureClassStates`, `RestoreClassStatesExact`, `PlaceClassStateExact`, `TryRevertRoomShift`, `CountRoomOverlapsExcluding`, `ComputeCandidateLocalSoftScore`, `CollectLiveHotspots`.
- `Acatime.Algorithm.Genetic/Models/Genetic/Individual.ItcMacroLns.cs`
  - Оператор `OP:14`: `TryItcMacroLns` (`CallBudgetMs = 25`, `ReinsertNodeCap = 200`).
  - Телеметрія: `LnsCalls`, `LnsUnitWins`, `LnsCliqueWins`, `LnsRuinWins`, `LnsTotalGain`, `LnsVirtualRejects`, `LnsTicks`, `ItcLnsTelemetrySummary`.
  - Mode 1 (coupled units): `SelectWeightedClasses`, `GetHardSyncUnit`, `RankClassDomainsByLocalScore`, `FindCompatibleUnitAssignments`, `TryMoveCoupledUnitsWithEviction`, `TryCollectMoveEvictionSet`, `TryPlaceTargetsAndReinsertEvicts`.
  - Mode 2 (soft cliques): `SelectWeightedClique`, `FindSiblingTimeClique`, `RunTimeCliqueConsensusAlignment`, `RunSequentialCliqueFlip`, `TryApplyFlipStepInPlace`, `RunSameRoomCliqueAlignment`.
  - Mode 3 (coupled ruin): `SelectWeightedSingleClass`, `RunCoupledSubproblemRuin`.
  - Точні перевірки конфліктів по `PairNumber`: `FindExactCellBlockers`, `HasZeroExactCellBlockers`, `CollectOrCheckExactCellBlockers`.
- `Acatime.Algorithm.Genetic/Models/Genetic/Individual.cs`
  - Інкрементальна синхронізація `_itcEvaluator` для `OP:9..13`: `CaptureEvalStatesForTrackers`, `RestoreTouchedSnapshotAndEval`, `UndoSeriesPlacementExact`, `LastAppliedOrigEval`.
  - Виклики: `TryBestDomainMutation` (`OP:9`), `TryApplySeriesDomainInPlace` (`OP:10`), `CommitBestTouchedSnapshot`, `TryEvictChainSingleClone` (`OP:11`), `TryRoomAwareEvictChainSingleClone` (`OP:12`), `TryClusterRuinRepair` (`OP:13`).
- `Acatime.Algorithm.Genetic/Services/GeneticScheduleAlgorithmUnit.cs`
  - `PopulationDoubleClassMutationItc`, `TryMutationTournament` (теж використовують `LastAppliedOrigEval` + `UndoSeriesPlacementExact`).
- `Acatime.Algorithm.Genetic/Models/AlgorithmParams.cs`
  - `ExtraItcOperators` (`4` = `ga_base_itcinc`, `6` = увімкнений `OP:14`), `ItcMacroLnsPeriod` (дефолт `36`), `ItcMetaFile`, `ItcJointRoomEnabled`.
- `Acatime.Algorithm.Genetic/Diagnostics/MoveJevJepaModel.cs` + `experiments/learned-search/export_move_jepa.py`
  - Референсний шаблон zero-alloc чистого C# інференсу з JSON-експортом із PyTorch (перевірено паритет `< 1e-5f`).
- `AcaTime.Algorithm.Genetic.Tests/ItcIncrementalEvaluatorTests.cs`
  - `82` unit-тести (включно з 7 регресійними тестами на `RestoreClassStatesExact`, `SameAttendees` з `min_travel`, тай-брейкінг у компараторах, joint enumeration для coupled units, sequential clique flip, cluster group pair check, і `OP:9` + `Commit` із `SameRoom`).

### Скрипти бенчмарків

- `experiments/learned-search/ab_ga_jev_jepa.sh` — парний A/B запуск (`ga_base_itcinc`, `ga_lns_itcinc` тощо), перевірка живлення `check_power_mode` (`EXPECTED_LPM=0`), експорт результатів через `score_itc_roomopt.py`.
- `experiments/learned-search/score_itc_roomopt.py` — постоптимізація кімнат (`roomsearch -> [roomfeedback] -> roomopt`) + `score.py`.
- `itc2019-benchmark/tools/score.py` і `itc2019-benchmark/tools/post.py` — офіційна спека підрахунку штрафу та перетворення слотів у кандидати.

---

## 3. Жорсткі правила та типові пастки (обов'язково прочитати перед змінами)

1. **Заборонено змінювати:**
   - `itc2019-benchmark/tools/`
   - `itc2019-benchmark/out/` (існуючі вхідні `meta.json` і `seed-*-run.json`)
   - `docs/` (якщо окремо не просили)
   - `AcaTime.ScheduleGenerator/appsettings.json`
2. **Увага до регістру шляху в git на macOS (APFS, `core.ignorecase=true`):**
   - На диску папка називається `AcaTime.Algorithm.Genetic/`, але в git вона затрекана як **`Acatime.Algorithm.Genetic/`** (маленька `t`).
   - Вже затрекані модифіковані файли додаються через `git add Acatime.Algorithm.Genetic/...`, а **нові** невідстежувані файли з диска (`AcaTime.Algorithm.Genetic/<rel>`) потрібно індексувати під канонічним префіксом:
     `sha=$(git hash-object -w "AcaTime.Algorithm.Genetic/<rel>") && git update-index --add --cacheinfo "100644,$sha,Acatime.Algorithm.Genetic/<rel>"`
   - Завжди перевіряй `git diff --cached --name-only`, щоб git не створив дублікат `AcaTime.Algorithm.Genetic/` поруч із `Acatime.Algorithm.Genetic/`.
3. **Інваріант точного відкату (`0` дрейфів і `0` провалених ILS):**
   - Будь-яка пробна дія або `LnsVirtualRejects` в `OP:14` чи іншому операторі **зобов'язана** відновлювати одночасно трекери (`RestoreTouchedSnapshot`) **і** інкрементальний стан `_itcEvaluator` (`RestoreClassStatesExact` + `TryRevertRoomShift`) разом із `currentEstimation`.
   - Після кожної зміни перевіряй: `drifts=0`, `roomConf=0`, `ILS failed=0`, `exact=True` (`1_000_000 - bestEst == direct score.py total`).
4. **Дві метрики оцінки:**
   - Завжди перевіряй **обидві**:
     1. **Direct C# `score.py`** (конвертація сирого `run-genetic-*.json` за exact slot-to-candidate збігом + C# `room` без перепризначення кімнат).
     2. **`+roomopt`** (`scores-roomopt.jsonl`).
5. **Чисті умови заміру:**
   - Таймінгові A/B прогони (`TIMEOUT=60`) робити ТІЛЬКИ від мережі (`AC Power`), при `lowpowermode=0`, без паралельних збірок/браузера/зайвого CPU, і завжди в нову папку `OUT_ROOT`.
6. **Не міняй умови парного тесту:** `ga_base_itcinc`, `ga_lns_itcinc` і майбутня `ga_macro_jepa_itcinc` повинні збиратися з одного й того ж коду ядра (щоб ізолювати реальний приріст саме архітектури Stage 2).

### Готові базові команди перевірки

```bash
# 1. Unit-тести та Release-збірка
dotnet test AcaTime.Algorithm.Genetic.Tests/AcaTime.Algorithm.Genetic.Tests.csproj -c Release --verbosity minimal
dotnet build itc2019-benchmark/runner/AcaTime.ItcRunner.csproj -c Release -v minimal

# 2. Перевірка живлення перед бенчмарком
pmset -g batt && pmset -g | grep lowpowermode

# 3. Швидкий 15s smoke gate
OUT_ROOT=/Users/daniilmiroshnykov/code/dotnet/AcaTime.Common/experiments/learned-search/data/ab-smoke-check \
  DATASETS="tg-fal17 tg-spr18" ARMS="ga_lns_itcinc" SEEDS="1" TIMEOUT=15 \
  bash /Users/daniilmiroshnykov/code/dotnet/AcaTime.Common/experiments/learned-search/ab_ga_jev_jepa.sh

# 4. Повний 60s парний A/B (онови OUT_ROOT на нову назву)
OUT_ROOT=/Users/daniilmiroshnykov/code/dotnet/AcaTime.Common/experiments/learned-search/data/ab-stage2-60s \
  DATASETS="tg-fal17 tg-spr18" ARMS="ga_base_itcinc ga_lns_itcinc ga_macro_jepa_itcinc" SEEDS="1 2 3" TIMEOUT=60 \
  bash /Users/daniilmiroshnykov/code/dotnet/AcaTime.Common/experiments/learned-search/ab_ga_jev_jepa.sh
```

---

## 4. План робіт для Stage 2 (`Macro-JEPA` поверх `OP:14`)

Мета Stage 2: навчити легку action-conditioned **Macro-JEPA** (`d=64`, `<0.3 мс` на 48–64 макро-цілей у C#) вибирати, **який саме макро-хід (Mode 1/2/3 і який саме coupled-unit / time-clique / ruin-anchor)** вартий ~`10 мс` пошуку, а коли `OP:14` краще пропустити або заглибити.

### Етап 2.1 — Колектор макро-траєкторій (`ItcMacroLnsTraceFile`)
- **Задача:** логувати кожну реальну макро-дію (або кандидата перед запуском) усередині `TryItcMacroLns` у компактний NDJSON/CSV-трейс (під окремим прапорцем `AlgorithmParams.ItcMacroLnsTraceFile`, щоб не впливати на бойові таймінги, коли вимкнено).
- **Що логувати (усе масштабно-інваріантно, без абсолютних ID класів/дат):**
  - **Pre-state (глобальний контекст, ~8–10 ознак):** `norm_cost`, `progress_frac`, `stagnation_iters`, `num_hot_classes_frac`, `num_hot_cliques_frac`, `same_days_ratio`, `same_room_ratio`, `time_pen_ratio`, `recent_op14_win_rate`.
  - **Macro-Action / Target features (~18–22 ознак):**
    - `mode` one-hot (`unit` / `time_clique` / `same_room_clique` / `ruin_anchor`);
    - `norm_regret` або `norm_wcost`, `regret_rank_pct`;
    - `unit_size`, `clique_size`, `degree_hard`, `degree_soft`, `has_same_attendees`;
    - `domain_count_log`, `tightest_room_slack`, `min_hard_blockers_top4`, `avg_blocker_degree`;
    - для Mode 2 кліки: `majority_ratio`, `minority_size`, `dispersion`, `has_sibling_clique`, `sibling_overlap`;
    - онлайн-пам'ять таргету: `recent_fail_count`, `iters_since_last_try`, `last_delta`.
  - **Post-state (~12–16 структурних ознак цільового кластера/кліки після відпрацювання спроби):** зміна `regret`/`wcost`, зміна `min_hard_blockers`, зміна `majority_ratio`, `evicted_count`, `reinsert_ok`, чи спрацював каскад.
  - **Outcome (для value/ranker + cost model):** `realized_delta`, `is_win = (realized_delta > 0)`, `elapsed_ms`, `virtual_reject`.
- **Збір датасету (суворий split без витоку даних!):**
  - Зібрати траєкторії з різних станів (холодні/теплі/пізні) по `tg-fal17`, `tg-fal17-cold` та інших наявних ITC-інстансах у `itc2019-benchmark/out/` (якщо для них є `meta.json` і `seed-*-run.json`, наприклад `iku-fal17`, `lums-fal17`, `lums-spr18`), а **`tg-spr18` залишити як held-out тест** (або провести leave-one-instance-out крос-валідацію).
  - Переконатися, що в трейсі достатньо позитивних перемог (`win`) і негативів (`delta <= 0`) по всіх 3 режимах (при зборі можна тимчасово знімати ранній ліміт, щоб зафіксувати і приклади Mode 3).

### Етап 2.2 — Офлайн-тренування `Macro-JEPA` + жорсткий Go/No-Go Gate (`train_macro_jepa.py`)
- **Архітектура (`d_latent = 64`, ~30K–80K параметрів, zero-overhead для C#):**
  - Context encoder `E_ctx(s_global, target_feats) -> z` (2-шаровий MLP + LayerNorm/SiLU або легкий gated block).
  - EMA target encoder `E_tgt(s'_cluster) -> z'` (оновлюється як EMA від `E_ctx`, без колапсу).
  - Action-conditioned predictor `P(z, a_mode_feats) -> z_hat'`.
  - Втрата JEPA: cosine + smooth-L1 по `(z_hat', stopgrad(z'))` + VICReg variance/covariance регуляризація.
  - Readout голови з `[z, z_hat', z_hat' - z]`:
    - `p_win` (BCE + focal/class weighting, бо перемог ~1%),
    - `pred_log_gain` (`log1p(max(0, delta))`),
    - `pred_ms` (передбачення часу спроби `elapsed_ms`),
    - рейтинг цілі: `score = p_win * expm1_clamped(pred_log_gain) / max(1.0, pred_ms)` (очікуваний `gain / ms`).
- **Жорсткий Go/No-Go Gate перед портом у C#:**
  - На **held-out інстансі (`tg-spr18`)** офлайн-оцінка повинна показати:
    1. **AUROC >= 0.72** на класифікації `win` vs `fail` (без overfit на тренувальному наборі).
    2. **Top-3 Lift >= 2.5x** за реалізованим `win-rate` або `gain / ms` порівняно з поточним регрет-семплінгом (`SelectWeightedClasses` / `SelectWeightedClique`).
    3. Стабільність без latent-колапсу (немає виродження ембедінгів в одну точку).
  - **Правило:** якщо офлайн-гейт не пройдено — не витрачати час на C#-порт, а доопрацювати ознаки конфліктної топології (чому саме Mode 1/2/3 ламається або виграє) чи баланс вибірки.

### Етап 2.3 — Чистий C# Zero-Alloc інференс (`MacroJepaModel.cs` + `export_macro_jepa.py`)
- За зразком `Acatime.Algorithm.Genetic/Diagnostics/MoveJevJepaModel.cs` та `experiments/learned-search/export_move_jepa.py`:
  - Реалізувати pre-allocated scratch buffers (нуль алокацій у гарячому циклі `OP:14`).
  - Експортувати навчені ваги в компактний JSON (`experiments/learned-search/data/macro-jepa-model.json` або інший явний шлях у параметрах `AlgorithmParams.MacroJepaModelFile`).
  - Написати unit-тест (`MacroJepaModelTests.cs`), що перевіряє:
    1. числовий паритет Python vs C# (`max diff < 1e-5f`);
    2. латентність батчу з `48–64` кандидатів у Release `< 0.35 мс`.

### Етап 2.4 — Бойова інтеграція в `TryItcMacroLns` + Online TTA + Latent Tabu
1. **Єдиний батч-оцінювач пулу кандидатів:** на старті `TryItcMacroLns` формуємо пул `~32` Mode 1 юнітів + `~16` Mode 2 клік + `~16` Mode 3 якорів, за `< 0.3 мс` проганяємо через `MacroJepaModel`.
2. **Вибір із дослідженням (Exploration):** не брати жадібно 100% часу — комбінувати top-ranking за `score` + невеликий `epsilon-greedy / UCB` бонус і **онлайн-штраф повторів / Latent Tabu** (коли пара `(z_hat', target)` щойно дала `delta == 0`, її ранг тимчасово згасає).
3. **Адаптивний бюджет і скіп (`< 1 мс`):**
   - Якщо `max p_win < tau_skip`, достроково виходити з `OP:14`, віддаючи CPU швидкому ГА (`ILS`), і збільшувати період виклику.
   - Якщо `max p_win > tau_deep`, тимчасово розширювати бюджет `CallBudgetMs` (наприклад, до `40–45 мс`, `maxEvict = 16`), даючи шанс глибшим каскадам Mode 2 та Mode 3 ruin.
4. **Легка онлайн-адаптація (TTA):** оновлювати останній лінійний шар readout-голови за реальними виходами `(delta, ms)` під час поточного 60-секундного прогону (з жорстким кліпінгом і fallback при деградації).
5. Додати конфігурацію `ga_macro_jepa_itcinc` в `experiments/learned-search/ab_ga_jev_jepa.sh`.

### Етап 2.5 — 3-arm A/B верифікація (60 с, за бажанням 300 с)
- Запустити парний A/B:
  `ARMS="ga_base_itcinc ga_lns_itcinc ga_macro_jepa_itcinc"` на `tg-fal17` і `tg-spr18` (мінімум 3 сіди, `TIMEOUT=60`).
- **Критерій успіху Етапу 2:**
  - `ga_macro_jepa_itcinc` статистично впевнено перемагає **і `ga_base_itcinc`, і `ga_lns_itcinc`** за середнім значенням Direct `score.py` і `+roomopt` на held-out `tg-spr18` (і тримає або покращує `tg-fal17`);
  - підвищення hit-rate `OP:14` (більше виграшів на секунду витраченого LNS-часу);
  - `drifts=0`, `roomConf=0`, `hard_violations=0`, `ILS failed=0`, `exact=True`.

---

## 5. Паралельний інженерний трек B (окремі ізольовані коміти та A/B)

Ці покращення не варто змішувати в один коміт із `Macro-JEPA`, щоб кожен A/B-тест чесно показував свій ефект:
- **B1 — Внутрішньопошуковий Room Polish (потенціал до `-660` на `tg-spr18`):**
  - +`roomopt` знайшов `-660` поверх прямого C# на `tg-spr18 s3` (`19,826 -> 19,166`), бо в пошуку бракує легкого перерозподілу кімнат (Kuhn/bipartite або цільового `SameRoom` + `dist` обміну кімнатами між перетинаючимися класами).
- **B2 — Зниження вартості `validate` і `clone`:**
  - У профілі за 60 с `validate=15–22s` і `clone=4.9–7.3s`. Якщо скоротити їх у швидкому ITC-інкрементальному режимі без втрати безпеки, і `ГА`, і `OP:14` отримають більше ітерацій на 10–25%.
- **B3 — Розширення бенчмарку на інші ITC-2019 інстанси:**
  - Перевірити `ga_lns_itcinc` та `ga_macro_jepa_itcinc` на інших датасетах (якщо підготовлені `meta.json` і `seed-*-run.json`, наприклад `iku-fal17`, `lums-fal17`, `lums-spr18`).

---

## 6. Stage 2.1–2.2 офіційний результат (2026-12-03): колектор працює, офлайн-gate 2.2 = **NO-GO**

**Етап 2.1 (виконано):** `ItcMacroLnsTracer` (NDJSON, прапорець `ItcMacroLnsTraceFile`,
нульовий вплив коли вимкнено; post-фічі target-а рахуються лише в tracer-гілці через
`ClassRegretNow`/`CliqueViosNow`). 84/84 unit-тести, smoke-gate за §3 зелений
(`drifts=0, roomConf=0`, feasible/hard=0 обидва датасети). Датасет
`data/macro-traces-v2`: 30 прогонів (tg-fal17, tg-fal17-cold, lums-fal17, lums-spr18
× 6 seed), 239,708 attempt-ів, 1,071 win (0.45%), усі 3 режими, split-manifest без
витоку (held-out = tg-spr18).

**Етап 2.2 (NO-GO, Етапи 2.3–2.5 заморожені):** Macro-JEPA (d=64, JEPA-loss + focal
p_win + gain/ms) навчена на train/val, gate на held-out tg-spr18 (84,675 attempt /
19,332 унікальних таргетів, 79/52 wins, win-rate 0.09%):

| варіант | AUROC (gate ≥0.72) | top-3 lift (gate ≥2.5×) | top-1 lift (унікальні таргети) |
|---|---|---|---|
| база 4еп | 0.686 | 1.78× | — |
| A: 8еп, lr 5e-4, +val | 0.852 | 1.71× | — |
| B: MLP без JEPA-loss | 0.876 | 1.57× | 0.95× |
| C: 12еп, lr 3e-4 | 0.842 | 1.57× | — |
| +within-call фічі (v2, витік прибрано) | 0.525 | 1.78× | — |
| +lums-дані, fixed-JEPA | 0.513–0.582 | 1.64× | 0.20× |
| бейзлайн progress_frac-only | **0.798** | — | 0.25× |

**Діагноз:** на heldout перемоги сидять у 51 з 5351 call (концентрація), transfer gap
(train = фактично одна інстанція; lums дають 4–10 OP:14-спроб на прогон і 0 wins, iku
infeasible at 60 s). Жодна модель не обганяє навіть progress_frac-бейзлайн на heldout.
Єдиний позитивний сигнал — тривіальний skip-gate по progress_frac: skip 30% пізніх
викликів зберігає 97.6% gain / 98% win-calls і економить 29.5% call_ms → перевіряється
не C#-портом моделі, а параметром (див. Крок 2 нижче / наступний коміт).

**Рішення:** офлайн нейро-ранкер (2.3–2.5) **не робимо**; далі — адаптивний backoff/skip
OP:14 (Крок 2) і Трек B (B1 room polish, B2 validate/clone).

## Крок 2 — РЕЗУЛЬТАТ (60s парний A/B, AC Power, lowpowermode=0, 3 сіди, data/ab-op14-skip-backoff-60s)

Нові опціональні параметри (дефолт = вимкнено, ga_lns_itcinc не змінюється):
`ItcMacroLnsMaxProgressFrac` (skip OP:14 при elapsed_frac > τ) і
`ItcMacroLnsAdaptiveBackoff` (період OP:14 36→72→144→240 після порожніх викликів,
скидається при перемозі; cooldown 50 ітерацій на провалені таргети).

| датасет | метрика | ga_lns_itcinc | ga_lns_skip70 | ga_lns_backoff |
|---|---|---|---|---|
| tg-fal17 | direct mean (3 сіди) | 6432.7 | 6559.3 (+1.97%) | 6598.0 (+2.57%) |
| tg-fal17 | +roomopt mean | 6432.7 | 6516.0 (+1.29%) | 6575.0 (+2.21%) |
| tg-spr18 | direct mean | 20774.0 | 20564.7 (−1.01%) | 20827.3 (+0.26%) |
| tg-spr18 | +roomopt mean | 20854.0 | 20918.0 (+0.31%) | 21387.3 (+2.56%) |

Аудит: 18/18 feasible=True, hard=0, roomConf=0, verifyDrifts=0, exact=True.

**Рішення:** жоден arm не покращує/не тримає обидва датасети без регресії на
tg-fal17 → **skip70 і backoff НЕ приймаємо**, лишаємо ga_lns_itcinc як є.
Пізні OP:14-виклики на fal17 дають реальні перемоги (skip їх вбиває), тому
прогресивний skip-gate з offline-аналізу (2.2) не переноситься в live-режим.
Параметри лишаються в коді з дефолтом off. Далі — Трек B (B1 room polish, B2 validate/clone).

## Крок 3 / Трек B1 — РЕЗУЛЬТАТ (Room Polish) ✅ ПРийнЯТО

Реалізація: `ItcIncrementalEvaluator.RunRoomPolish(maxClasses, budgetMs, changedOut)`
(1-move re-opt кімнати + 2-opt swap, лише conf==0, hard SameRoom-групи не чіпає)
+ `Individual.TryRoomPolish` — застосування змін через DTO-рівень
(SetSlotUnAssigned/SetSlotAssignedGenetic, бо ApplyRoomsToOwner не синхронізує
assignedClassrooms і призводить до "room вже зайнята" mid-search).
Параметри (дефолт off): ItcRoomPolishPeriod=12, ItcRoomPolishMaxClasses=96, ItcRoomPolishBudgetMs=5.
Юніт-тест RoomPolish_MovesClassToFreeCheaperRoom_KeepsRoomConfZeroAndHardSameRoomIntact; 85/85.

60s парний A/B (3 сіди, AC Power, lpm=0, data/ab-roompolish-60s), нижче = краще:

| датасет | метрика | ga_lns_itcinc | ga_lns_roompolish | дельта |
|---|---|---|---|---|
| tg-fal17 | direct mean | 6558.7 | 6357.7 | −201 (−3.07%), 3/3 wins |
| tg-fal17 | +roomopt mean | 6582.0 | 6421.0 | −161 (−2.45%), 3/3 wins |
| tg-spr18 | direct mean | 20534.0 | 19945.3 | −589 (−2.87%), 3/3 wins |
| tg-spr18 | +roomopt mean | 20867.3 | 19995.3 | −872 (−4.18%), 3/3 wins |

Аудит: 12/12 feasible=True, hard=0, roomConf=0, verifyDrifts=0, exact=True.
Новий рекорд 60s: tg-spr18 direct 18752 (seed 2), roomopt 18882.

**Рішення:** ga_lns_roompolish ПРИЙМАЄМО як новий базовий LNS- Tuk (B1 done).
Далі — B2 (прискорення validate/clone при _itcEvaluator != null).

## Проба нових сідів (iku/lums) на ga_lns_roompolish, 60s seed=1 (data/probe-roompolish-60s, probe-nopolish-60s)

- iku-fal17: досі infeasible за 60s (hard=3, cost≈118k) навіть з новим сідом — для 60s на цьому маку замalo.
- lums-fal17: cost≈1496–1627 (сходиться рано, ~22s), але score.py feasible=false через roomConf>0 (n_violations=112) — те саме БЕЗ room polish → це властивість сіду/даних, не регресія B1.
- lums-spr18: cost≈748–759, roomConf=4 у evaluator і n_violations=62 (NotOverlap) — ідентично з і без polish; OP:14: 22 виклики, 0 wins (сигналу макро-LNS там обмаль, як і раніше).
- drifts=0 всюди. Висновок: для multi-instance навчання JEPA наступного тижня чисті feasible 60s-трейси дають лише tg-fal17 і tg-spr18; lums треба room-aware api-scheduledata або довший бюджет, iku-fal17 — >60s.

## Stage 3 — Online Self-Supervised JEV-JEPA (над ga_lns_roompolish, коміт 1af1b1b)

### Крок 0 — діагностика басейнів (60s, seed=1, ga_lns_roompolish, data/basin-diag-60s)
Лог-only `BasinDiag` (BasinDiagFile, NDJSON; off за замовчуванням, drifts=0, логіка пошуку не змінена):

| метрика | tg-fal17 | tg-spr18 |
|---|---|---|
| ILS-епізодів за 60s | 3227 | 2007 |
| епізодів, що завершились на score == best | 3227 (100%) | 2007 (100%) |
| з них той самий локальний мінімум (hamming ≤ 2 vs best) | 1 (0.0%) | 8 (0.4%) |
| пар витіснень (moved→evicted), перші 10s | 23 180 (uniq 3068) | 17 776 (uniq 2010) |
| пар витіснень за 60s | 158 705 (uniq 4716) | 116 414 (uniq 3360) |

Висновок: майже кожен ILS-епізод повертається до best за score, але майже завжди в ІНШУ
конфігурацію (рівний cost, hamming великий) — і є щільний онлайн-потік тисяч реальних
пар витіснень на поточному інстансі (ідеально для online JEPA без transfer gap).

### Крок 1 — OnlineJepaCouplingModel.cs (чистий C#, d=16, zero-alloc) ✅
`Acatime.Algorithm.Genetic/Diagnostics/OnlineJepaCouplingModel.cs`: E[c] ∈ R^16 (float[N*16]),
детермінована ініціалізація з нормованих статичних ознак через seeded ортонормовану
проєкцію + L2; RecordCouplingBatch — InfoNCE (tau=0.2, K=4 негативи) з явним аналітичним
SGD (lr=0.05, double-накопичення) + негайною L2-нормалізацією; GetLatentKnnCluster —
топ-k за dot без алокацій. Не вмикається в бойовий пошук за замовчуванням.
Тести (OnlineJepaCouplingModelTests): FD-перевірка градієнта InfoNCE |analytic−numeric|<1e-4,
функціональний (3 приховані кластери, 200 оновлень → recall@5 ≥ 0.90, норми == 1±1e-5),
швидкість (1000 батчів + 100 knn < 10ms). 88/88 тестів.

### Крок 2 — OnlineBasinJevModel.cs ✅ (коміт stage3 step2)
`Acatime.Algorithm.Genetic/Diagnostics/OnlineBasinJevModel.cs` (d=16, чистий C#, zero-alloc):
ComputeConflictState (зважена log1p(regret) сума E[c] + L2), ComputeClusterEmbedding,
архів басейнів 64×16 з новизною (1−dot) і дедупом >0.01, residual JEPA-предиктор
Z_hat=(Z_before+Wp·u)/||·|| (u=[Z;z_c]∈R^32, Wp старт 0), голова dE_hat=w_e·[Z_hat;z_c]+b_e,
Update — аналітичний SGD (double, lr=0.05, wd=1e-3, clip 1.0), ScoreCluster=JEV=dE+β·novelty.
Тести: FD градієнтів Wp/w_e/b_e <1e-4 (в процесі знайдено й виправлено баг: норма raw
бралась після нормалізації), функціональний (100 оновлень → cosine loss падає, архів
dedup, JEV вище ранжує новий басейн), швидкість 100 Score+Update <5ms. 91/91 тестів.

### Крок 3 — інтеграція в ILS + 3-arm 60s A/B (data/ab-stage3-escape-v2-60s, v3-60s)
Параметри (дефолт off, ga_lns_roompolish незмінний): ItcBasinEscapeMode=none|random|jev_jepa,
ItcBasinEscapePeriod=6, ItcBasinEscapeClusterSize=6, ItcBasinEscapeBeta=0.5.
Збір пар (moved→evicted) з OP:11/12/14 → кільцевий буфер 64 → coupling.RecordCouplingBatch;
на старті/фініші ILS-епізоду — basin.Update + AddToArchive; кожен 6-й епізод — кластерний
ecape (jev_jepa: 14 knn-кластерів навколо гарячих якорів + ScoreCluster + 15% epsilon;
random: той самий бюджет, випадковий кластер). Безпечний escape — TryClusterEscapePerturb
(рухає серії лише в zero-blocker домени, hard=0/roomConf=0 перевіряє, двофазний room re-sync).
Баг fixed: TryRoomPolish переведено на двофазний unassign→assign (інакше "room вже зайнята").

60s A/B, 3 сіди (v2) + 2 сіди (v3, seeds 2/4 після фікса), AC Power, lpm=0, lower=better:

| датасет | метрика | base | rand_escape | jev_jepa |
|---|---|---|---|---|
| tg-fal17 (v2, 3 сіди) | direct mean | 6469.3 | 6435.0 | **6423.3 (−0.7%)** |
| tg-fal17 (v2) | roomopt mean | 6506.0 | 6487.0 | **6486.7 (−0.3%)** |
| tg-spr18 (v2, 3 сіди) | direct mean | 20122.0 | 20219 (1 crash у v2) | **19338.7 (−3.9%)** |
| tg-spr18 (v2) | roomopt mean | 20472.0 | 20489 | **19428.7 (−5.1%)** |
| tg-spr18 (v2+v3, 5 сідів) | direct mean | 20283.2 | — | **19833.2 (−2.2%)** |

Аудит: drifts=0 у всіх прогонах, 0 винятків після фікса (v3), feasible/hard=0/roomConf=0.
Телеметрія JEV-JEPA (60s): pairs≈107–133k, batches≈1.7–2.1k, basinUpd≈2.2–3.1k,
escapes≈375–517, escapeWins=0, avgNov≈0.003 (архів швидко покриває плато — novelty-терм
майже неактивний; виграш дає сам механізм кластерного escape + JEV-ранжування кластерів).
Рішення: jev_jepa — кращий arm на tg-spr18 (−2.2% direct / −5.1% roomopt на 3 сідах),
нейтральний на tg-fal17 (−0.3…−0.7%). Приймаємо як новий чемпіон поверх roompolish.

### Крок 3 — ФІНАЛЬНА 5-сідна таблиця (ab-stage3-final-v2-60s, AC, lpm=0, 5 сідів, lower=better)
Аудит base: профілі v2 base == B1 (validate ~15s, clone ~5-6s, ILS ~3.1-3.3k епізодів,
best у тому ж діапазоні) — двофазний фікс TryRoomPolish не змінив швидкість/логіку;
розкид fal17 direct 6316-6724 по всіх прогонах — це variance сідів, не регресія.

| датасет | метрика | base | rand_escape | jev_jepa |
|---|---|---|---|---|
| tg-fal17 | direct mean (s1..s5) | 6469.6 | 6479.6 (+0.15%, 2/5) | 6479.2 (+0.15%, 2/5) |
| tg-fal17 | roomopt mean | 6515.8 | 6509.8 (−0.09%, 2/5) | 6517.2 (+0.02%, 2/5) |
| tg-spr18 | direct mean | 20227.2 | 20747.2 (+2.57%, 1/5) | 20354.8 (+0.63%, 2/5) |
| tg-spr18 | roomopt mean | 20623.2 | 21119.2 (+2.41%, 2/5) | 20984.8 (+1.75%, 1/5) |

30/30 прогонів: 0 exceptions (після фікса room-conflict reject у TryPlaceSeries/
TryPlaceSeriesForEvictChain + RebuildClassroomIndex), drifts=0, всі feasible, hard=0,
roomConf=0, exact=True. 91/91 тестів.
Телеметрія JEV-JEPA (60s): pairs≈103-134k, escapes≈370-530, escapeRec≈99%,
escapeWins=0, avgNov≈0.003-0.004 (top-16 Z) — novelty-терм неінформативний на плато.

**Чесний висновок Stage 3:** онлайн basin-escape реалізований і безпечний, але на
60s A/B він НЕ дає стабільного виграшу над base (ранішній −3.9%/−5.1% на 3 сідах був
driven by seed 2; на 5 сідах — нейтрально/в мінус у межах шуму). escapeWins=0:
кластерні escape майже ніколи не дають новий best за бюджет епізоду.
Фінальний чемпіон для статті: **ga_lns_roompolish** (B1, −2.5…−4.2% vs ga_lns_itcinc,
рекорд tg-spr18 18752 direct / 18882 roomopt за 60s vs 20400 avg UniTime 2h).
Stage 3 — задокументований negative result з повним артефактом (код, тести, телеметрія).
