using Xunit;

// Діагностичні моделі (OnlineRuinJepa, OnlineRuinJepaAcaTime, OnlineBasinEscape, …) — статичні
// й скидаються/вмикаються через Reset(AlgorithmParams) у тестах. Паралельний запуск класів
// дозволяв одному тесту ввімкнути режим, поки інший виконував OP:13 — і той отримував інший
// кластер лише через чужий стан. 118 тестів виконуються ~1 с, тож серіалізація дешева.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
