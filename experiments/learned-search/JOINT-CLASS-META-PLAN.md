# JOINT-CLASS-META-PLAN — Дорожня карта прориву для `lums` і `iku`

**Гілка розробки:** `feat/joint-class-meta` (відгалужено від замороженого тега `v1.0-jev-jepa-meta` / `83e03ff` на `learned-decision-models`).  
**Мета:** зберегти та підсилити поточні результати ГА, Мета-солвера (`jev_jepa_meta`) і різницю між ними на `AcaTime` і `tg-*`, та при цьому досягти прориву на решті student-free інстансів ITC-2019 (`lums-fal17`, `lums-spr18`, `iku-fal17`, `iku-spr18`) — обганяючи середній 2-годинний UniTime за короткий бюджет (60–180 с).

---

## 1. Контекст і базова точка (`v1.0-jev-jepa-meta` / `83e03ff`)

| Датасет | Класи | Заняття (`meetings`) | Аудиторії | Наш поточний стан (60 с, AC) | UniTime (2 год) | Best Known / LB |
|---|---:|---:|---:|---|---|---|
| `tg-fal17` | `711` | `829` (`1.2/кл`) | `23` | `6,441` (`ga_base`) / `6,471` (`jev_jepa_meta`) | `5,817` best / `6,644` avg | opt `4,215` |
| `tg-spr18` | `676` | `1,036` (`1.5/кл`) | `24` | `18,752` best / `20,154` mean (`ga_lns+roomopt`) | `16,140` best / `20,418` avg | opt `12,704` |
| `lums-fal17` | `502` | `12,821` (`25.5/кл`) | `97` | `1,544` (`ga_base`) / `1,350` (`jev_jepa_meta`, best `1,345`; seed `1,602`) | `398` best / `411.1` avg | best `349` / LB `254` |
| `lums-spr18` | `487` | `12,997` (`26.7/кл`) | `73` | seed `826` (на `83e03ff` ще не проганяли) | — | best `95` / LB `24` |
| `iku-fal17` | `2,641` | `37,044` (`14.0/кл`) | `214` | заблокований на `70` колізіях (`5` пар × `14` тижнів) | `27,867` best / `29,553` avg | best `18,968` / LB `18,109` |
| `iku-spr18` | `2,782` | — | — | ще не запускали (без студентів) | — | — |
| `AcaTime A` | — | — | — | `1,565,233` (`ga_base`) / `1,688,257` (`jev_jepa_meta`, `+123k`) | — | — |

*(Примітка: решта 24 із 30 інстансів ITC-2019 містять студентів і вимагають student sectioning — це окремий клас задачі поза межами поточного curriculum-based профілю.)*

---

## 2. Діагностовані першопричини (виміряно на `83e03ff`)

### Причина A — 94.3% спаленого часу в `MetaFillerOperation` на `lums`
У лозі `experiments/learned-search/data/jepa-mc-20261207/fix2/lums-fal17__jev_jepa_meta__s1/stdout.log` (де `jev_jepa_meta` покращив сід `1,602 → 1,345`):
- `OP:9`: `4` виклики, `57 мс` (`14.25 мс/вик`), `posRew=0`
- `OP:10`: `604` викликів, `2,758 мс` (`4.57 мс/вик`), `posRew=0`
- `OP:11`: `462` виклики, **`22,793 мс`** (**`49.34 мс/вик`**), `posRew=0`
- `OP:12`: `105` викликів, **`16,810 мс`** (**`160.10 мс/вик`**), `posRew=0`
- `OP:14`: `20` викликів, `341 мс` (`17.05 мс/вик`), `posRew=0`
- `OP:15`: `282` виклики, `2,235 мс` (`7.93 мс/вик`), **`posRew=107`**

Усього на оператори пішло `44,994 мс`, із них **`42,418 мс` (`94.3%`)** зжерли `OP:9..12` з **нульовою нагородою**. Усі `-257` очок (`1,602 → 1,345`) зароблені фактично за **~2.5 с** роботи `OP:15` + `JEPA-Ruin`.
Механізм витоку:
1. У `AcaTime.Algorithm.Genetic/Services/GeneticScheduleAlgorithmUnit.cs` цикл у виборі оператора (`L1004–L1008`) поки `_metaBlockOpen && nowTs < _metaBlockDeadlineTs` безумовно викликає `MetaFillerOperation(_metaBlockArm, _metaBlockFills, iteration)` (`L850–L862`), яка крутить `9 + (fill % 4)`.
2. У детермінованому режимі (`ItcDeterministicEnabled == true`, `AcaTime.Algorithm.Genetic/Models/Genetic/Individual.cs:L1438-L1443`) `budgetMs` примусово ставиться в `long.MaxValue`, тож `OP:11`/`OP:12` на `lums` крутяться по `50–160 мс` далеко за межами `15-мс` бюджету блоку.

### Причина B — У 78× нижча пропускна здатність через `12,821–37,044` слотів у `Individual`
- `tg-fal17` має `829` занять (`1.2/клас`), `lums-fal17` — `12,821` (`25.5/клас`), `lums-spr18` — `12,997` (`26.7/клас`), `iku-fal17` — `37,044` (`14.0/клас`).
- Кожен пробний або прийнятий рух через `Individual` переставляє десятки `SlotTracker`-ів і клонує 12k слотів (`clone = 7,620 мс` на 2,097 мутацій), тому за 60 с `lums-fal17` робить лише `1,802` інкрементальні оцінки (проти `~141,609` на `tg-fal17`).
- При цьому `ItcIncrementalEvaluator` уже працює на рівні **класів** і витрачає **`1.91 µs` на оцінку** (`~500,000` оцінок/с, усього `3.4 мс` на весь прогін `lums-fal17`!).

### Причина C — Роздільний пошук `(час → аудиторії)` та жорсткі групи `SameRoom` на `iku`
- На `iku-fal17` лишається `70` колізій (`5` унікальних пар × `14` тижнів); при фіксованому часі CP-SAT доводить `INFEASIBLE`.
- `iku-fal17` має `102` жорсткі групи `SameRoom` (і `14,197` записів `travel`), `lums-fal17/spr18` — `2,782 / 3,292` вікон недоступності аудиторій і `3,499 / 2,077` `travel`.
- `AcaTime.Algorithm.Genetic/Services/CheapEval/ItcIncrementalEvaluator.cs` вже містить масиви та метрики: `HardSameRoomGroup` (`L80`), `HardSameRoomMembers` (`L81`), `HardSameRoomCommonRooms` (`L82`), `RoomConflicts` (`L1593`), `CurrentHardViolations` (`L1628`), `CurrentRoomConflicts` (`L1627`).

---

## 3. Трикроковий план (із жорсткими GO/NO-GO воротами)

### Крок 1 — Усунення мертвої добивки в `MetaFillerOperation` (Adaptive Fast Filler / Early Block Close)
- **Локалізація:** лише `_itcMeta == true` (`individual.ItcEvaluatorOrNull != null`) у `AcaTime.Algorithm.Genetic/Services/GeneticScheduleAlgorithmUnit.cs` (`MetaFillerOperation` `L850–L862`, `L1004–L1010`, `CloseMetaBlock` `L813–L847`). **Не чіпати** `AcaTime` (`_itcMeta == false`).
- **Суть змін:**
  1. Вести легку статистику для філер-операторів `OP:9..12` (кількість викликів, середній час виклику або EMA, накопичена нагорода).
  2. Поважати режим `ItcDeterministicEnabled`:
     - коли `ItcDeterministicEnabled == true` — не робити розгалужень за wall-clock часом; спиратися **лише на детерміновані лічильники** (`attempts >= 20 && rewards <= 0`) і не чіпати порядок RNG поза самим пропуском марного філера;
     - коли `ItcDeterministicEnabled == false` — пропускати `op ∈ {9..12}`, якщо `(attempts >= 3 && avgMs > 8.0)` АБО `(attempts >= 20 && rewards <= 0 && avgMs > 2.0)`.
  3. Якщо жодного швидкого продуктивного філера серед `OP:9..12` не лишилося — у точці `L1004` достроково викликати `CloseMetaBlock(individual)` замість спалювання блоку (контролер `CloseMetaBlock` уже спирається на `_metaPrimaryDelta / _metaPrimaryMs`, а блок одразу перевідкривається під виграшні ручки `Arm 2 / Arm 3 / Arm 4`).
  4. Попутно перевірити (і виправити, якщо локально та чисто) 1 збій консистентності `OP:17 -> class 0 room 7 is not in assignedClassrooms` (`consFail=1` на `lums-fal17`).
- **GO/NO-GO ворота (швидкий чек ~6 хв):**
  - `140/140` тестів + детермінізм `DETERMINISTIC`;
  - `lums-fal17` (`jev_jepa_meta`, 60 с): покращення ще мін. на `-150` очок (ціль **`< 1,200`** vs `1,350`), витрата `OP:9..12` впала з `94%` до `<10%`;
  - `lums-spr18` (`jev_jepa_meta`, 60 с): явне покращення нижче сіда `826` і відрив від `ga_base`;
  - `tg-fal17` і `AcaTime A`: без регресії (у `tg-fal17` `OP:9..12` швидкі `0.06–1.56 мс` і дають нагороду — повинні лишатися активними).

---

### Крок 2 — Class-Level Joint `(Time, Room)` Burst (LAHC / Great Deluge) усередині `ItcIncrementalEvaluator` + відкладена синхронізація в `Individual`
- **Мета:** підняти швидкість реальних сумісних `(time, room)` кроків на `lums` / `iku` з ~30/с до **~100,000+/с** прямо в наявному ГА + Мета-солвері.
- **Архітектура:**
  1. Новий/оновлений клас-рівневий burst-оператор (підключений як ручка Мета-солвера й опційно в портфель ГА): за один виклик (`15–25 мс` або фіксований лічильник кроків `stepsCap` при `ItcDeterministicEnabled=true`) виконує **`5,000–15,000` сумісних `(time, room)` кроків** напряму в робочій копії / стані `ItcIncrementalEvaluator` (одинарне перенесення `(time, room)`, своп 2 класів, локальне витіснення аудиторії).
  2. Жодних `Clone()` 12k `SlotTracker`-ів усередині burst-у! Проміжний пошук іде по масивах класів (`candIdx[c], roomIdx[c]`), а критерій прийняття — **LAHC / Great Deluge**, щоб пробивати 2–4-крокові бар’єри зайнятих дешевих аудиторій і запам’ятовувати найкращу точку у `int[ClassCount]`.
  3. **Тільки на виході з burst-блоку**, якщо знайдено покращення (або прийнятний вихід із плато), синхронізуємо в `Individual` **лише змінені класи** (`SetSlotUnAssigned` + `SetSlotAssignedGenetic` + `RepairRoomIndexEntries`), з обов’язковими перевірками `ITC-CONSISTENCY failures=0`, `drifts=0`, `roomConf=0`, `exact=True`.
- **GO/NO-GO ворота:**
  - `lums-fal17 < 411` за 60–180 с (обгін середнього 2-годинного UniTime `411.1`, наближення до `398` / `349`);
  - `lums-spr18` суттєво нижче `250` (рух до `95`);
  - `tg-fal17`, `tg-spr18`, `AcaTime A` без регресії; перевага `jev_jepa_meta > ga_base` збережена/підсилена; `140/140` тестів + `DETERMINISTIC`.

---

### Крок 3 — `HardSameRoomGroup` + Feasibility-First для `iku-fal17` та `iku-spr18`
- **Етап 3A (`iku-fal17`):**
  1. Атомарні кроки для `HardSameRoomGroup` у Class-Level Joint рушії з Кроку 2 (зміна спільної аудиторії з `HardSameRoomCommonRooms` для всієї групи + узгоджений зсув часу/аудиторії конфліктного члена).
  2. Двофазна цільова функція всередині burst-у: спершу мінімізація `HardPenaltyTotal + RoomConflicts → 0` із Conflict-Based Statistics (щоб вивести розклад у допустиму зону), далі — soft-оптимізація.
  3. Контрольний 10-хвилинний міст (за потреби для швидкої перевірки стелі якості): локальний CP-SAT `(time + room)` лише по 5 конфліктних кластерах `iku-fal17`, щоб одразу перевірити роботу Кроку 2 на допустимому `iku-fal17`.
- **Етап 3B (`iku-spr18`):**
  - Прогін того ж повного C# пайплайну на `iku-spr18` (`2,782` класи, 0 студентів) → закриття всіх **6/6** student-free інстансів ITC-2019.
- **GO/NO-GO ворота:**
  - `iku-fal17`: `feasible=True, hard_violations=0, roomConf=0, exact=True`; ціль якості **`< 29,553`** (середнє 2-год UniTime; найкраще `27,867`, best known `18,968`).

---

## 4. Незмінні правила безпеки й гігієни
- **Не чіпати** `learned-decision-models`, тег `v1.0-jev-jepa-meta`, `docs/`, `itc2019-benchmark/tools/`, `itc2019-benchmark/out/`, `AcaTime.ScheduleGenerator/appsettings.json`.
- **Не пушити** без окремого підтвердження користувача; **не комітити** артефакти в `experiments/learned-search/data/`.
- **macOS APFS git-регістр:** нові файли під `AcaTime.Algorithm.Genetic/` додавати в індекс під канонічним префіксом `Acatime.Algorithm.Genetic/...` через `git hash-object -w` + `git update-index --add --cacheinfo 100644,<sha>,Acatime.Algorithm.Genetic/<rel>`.
- **Протокол замірів:** AC + `lowpowermode=0`, `1` потік, перевірка ITC через `direct score.py`; спершу швидкий 60-с чек (5–8 хв), жодних сліпих годинних прогонів.

---

## 5. Статус на `808bb07` та план наступних перевірок і розвитку

### Досягнутий стан (`808bb07`, гілка `feat/joint-class-meta`)
Усі 3 кроки + Етап Б реалізовано без жодного хардкоду розмірів (`grep 1500 = 0`):
- **Двоярусна Online JEV-JEPA архітектура:** Макро-контролер `OnlineJevJepaMetaController` + Мікро-контролер `ItcBurstMicroPolicy` всередині `OP:20` (оновлюється кожні `512` валідних кроків за контекстом $\mathbf{z}_{\text{micro}} \in \mathbb{R}^8$, реально виміряною CPU-ціною кроків і дедуплікованим кредитом проривів) + `ItcBurstEscapeMemory` для кластерного виходу при `Reheat`.
- **Ключові інфраструктурні прориви:** `OP:20` Persistent Class-Level Joint `(Time, Room)` LAHC Burst (`~60k–114k` кроків/с), **Lazy ITC Best Snapshot** (копіювання `int[ClassCount]` за мікросекунди замість клонування 37k слотів — скоротило `clone` на `iku` з `63.5 с` до `< 0.3 с`), **Cost-Gated Legacy ILS**, Phase-1 Feasibility-First та атомарні ходи `HardSameRoomGroup` (Move E) й `HardSyncGroup` (Move F).
- **Якість і верифікація:** `152/152` тестів green, `0 warnings / 0 errors`, `DETERMINISTIC`, усі ITC-прогони підтверджені `direct score.py`: `exact=True`, `feasible=True`, `hard_violations=0`, `roomConf=0`, `drifts=0`, `ITC-CONSISTENCY failures=0`.
- **Зафіксовані результати:**
  - `tg-fal17` (60 с): `5,126` (`808bb07`; діапазон на гілці `4,858–5,176`) vs UniTime 2 год `5,817` best / `6,644` avg;
  - `tg-spr18` (60 с): `19,648–20,008` vs UniTime 2 год `20,418` avg;
  - `lums-fal17` (60 с): `433` (`808bb07`; діапазон на гілці `412–436`) vs UniTime 2 год `411.1` avg / `398` best;
  - `lums-spr18` (60 с): `137` (`808bb07`; діапазон на гілці `126–137`) vs best known `95`;
  - `iku-fal17`: допустимий за ~40 с з 0-room сіда, `31,330` за 180 с на `808bb07` (`29,093` за 600 с на `d3c9503`) vs UniTime 2 год `29,553` avg;
  - `AcaTime A` (60 с): `1,618,910–1,689,570` (`arms=2`, перевага над `ga_base` збережена).

### Перевірки перед заморозкою `v2.0-joint-class-meta` (коли буде стабільне живлення)
1. **Unseen out-of-sample перевірка 6-го student-free інстансу (`iku-spr18_reduced.xml`, `2,782` класи):** прогнати бінарником `808bb07` без жодних змін коду (`6/6`).
2. **Чиста статистична абляція (`ga_base` vs `op20_only` vs `ga_ucb` vs `jev_jepa_meta`)** + підтвердити 600-с прогін `iku-fal17` на `808bb07`.
3. **Заморозка релізу:** злити `feat/joint-class-meta` у `learned-decision-models` і поставити тег `v2.0-joint-class-meta`.

### Архітектурні ідеї наступного покоління (для Paper B та впровадження)
1. **Симетрія на `AcaTime`:** винести легкий detached burst поверх `CheapEvaluationEngine` (аналог `OP:20` + `MICRO-JEPA` для серій `AcaTime`), щоб прискорити виробничий пошук так само, як `ITC`.
2. **Популяція + Path Relinking / Crossover у L1-тіні:** тримати 2–4 паралельні detached-тіні `ItcIncrementalEvaluator` (~15 КБ кожна) і періодично схрещувати їх на рівні класів/кластерів — повертає справжній генетичний кросовер на швидкості мікросекунд.
3. **Посилення `ItcBurstEscapeMemory`:** підняти ефективність керованих втеч із локальних басейнів при стагнації (реальні `escWins > 0` на робочих прогонах).
4. **Production-інтеграція та модернізація до `.NET 10 LTS` (`../AcaTime` + `AcaTime.Common`):**
   - Уніфікувати `<TargetFramework>` у `AcaTime.Common` (`net8.0`/`net9.0` → **`net10.0` LTS** до листопада 2028) та в `../AcaTime` (`Web.Api`, `Models`, `Postgre`, `Services`, `Tests`, `TritonImport` і `../AcaTime/AcaTime.Web.Api/Dockerfile` `sdk:10.0` / `aspnet:10.0` + EF Core / Npgsql 10.x).
   - Оновити git-submodule `AcaTime.Common` у `../AcaTime` зі старого коміту `74595e7` на нову стабільну версію, перевірити Angular-білд, `docker-compose`, конфіги API/генератора (`CheapEvaluation=true` + перемикач між базовим ГА та Мета-солвером як безпечний fallback) перед деплоєм на факультетський сервер.
5. **Post-PhD Future Work:** окремий модуль `StudentSectioner` для решти 24 студентських інстансів ITC-2019.
