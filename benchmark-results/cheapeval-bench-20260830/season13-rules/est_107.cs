facultySeason =>
{
    // === Ініціалізуємо загальний бал розкладу ===
    int totalScore = 0;

    // === Дворівневий кеш: Група → День → Слоти в цей день ===
    var groupDaySlotsCache = facultySeason.GroupSubjects
        .SelectMany(gs => gs.Groups, (gs, group) => new { group.Id, gs.ScheduleSlots }) // Отримуємо всі групи та їхні слоти
        .GroupBy(x => x.Id) // Групуємо за `group.Id` (ідентифікатор групи)
        .ToDictionary(
            g => g.Key,
            g => g.SelectMany(x => x.ScheduleSlots)
                  .GroupBy(slot => slot.Date.Date) // Додаткове групування за днем
                  .ToDictionary(
                      d => d.Key,
                      d => d.ToList()
                  )
        );

    // === Перебираємо всі групи ===
    totalScore -= groupDaySlotsCache.Keys
        .SelectMany(groupId => groupDaySlotsCache[groupId] // Отримуємо всі дні для групи
            .Select(dateSlots => // Аналізуємо перевантаження у кожен день
            {
                var groupSlots = dateSlots.Value; // Всі заняття групи в конкретний день
                
                // === Формуємо список варіантів підгруп для даної групи ===
                var variants = groupSlots
                    .SelectMany(slot => slot.GroupSubject.Groups
                        .Where(g => g.Id == groupId)) // Відбираємо тільки потрібну групу
                    .Select(x => new { variant = x.SubgroupVariantId ?? 0, subgroup = x.SubgroupId ?? 0 });

                // === Групуємо за варіантами підгруп та визначаємо максимальне перевантаження ===
                var maxInVariants = variants
                    .GroupBy(v => v.variant) // Групуємо по варіанту підгрупи
                    .Select(g => new
                    {
                        Variant = g.Key,
                        MaxCount = g.GroupBy(x => x.subgroup)
                                    .Max(subGroup => subGroup.Count()) // Визначаємо максимальне навантаження в підгрупі
                    })
                    .ToList();

                // === Підраховуємо загальну кількість занять у варіантах підгруп ===
                var maxStudentLessons = maxInVariants.Sum(x => x.MaxCount);

                // === Якщо перевищено 3 заняття в день для підгрупи, додаємо штраф -200 ===
                return maxStudentLessons > 3 ? 2000 : 0;
            })
        )
        .Sum(); // Додаємо всі штрафи до загального результату

    return totalScore;
    System.Console.WriteLine($"3 pairs score: {totalScore}");
}
