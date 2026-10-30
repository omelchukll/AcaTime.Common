facultySeason =>
{
    int score = 0;

    // Отримуємо унікальні групи студентів за їхніми Id
    var uniqueGroups = facultySeason.GroupSubjects
        .SelectMany(gs => gs.Groups) // Розгортаємо вкладений список груп
        .DistinctBy(g => g.Id) // Вибираємо унікальні групи за їхнім ідентифікатором
        .ToList();

    // Створюємо словник, де ключ – Id групи, а значення – множина унікальних дат занять цієї групи
    var scheduledDatesByGroup = facultySeason.GroupSubjects
        .SelectMany(gs => gs.Groups, (gs, group) => new { group.Id, gs.ScheduleSlots }) // Поєднуємо групу з її розкладом
        .GroupBy(x => x.Id) // Групуємо за Id групи
        .ToDictionary(
            g => g.Key, // Ключ – Id групи
            g => g.SelectMany(x => x.ScheduleSlots) // Беремо всі розклади занять групи
                  .Select(s => s.Date.Date) // Вибираємо лише унікальні дати
                  .Distinct()
                  .ToHashSet() // Зберігаємо як множину для швидкого пошуку
        );

    // Генеруємо список всіх дат у межах сезону
    var allDates = Enumerable.Range(0, (facultySeason.EndSeason - facultySeason.BeginSeason).Days + 1)
        .Select(d => facultySeason.BeginSeason.AddDays(d).Date) // Додаємо кожен день від початку до кінця сезону
        .ToList();

    // Перевіряємо кожну групу
    foreach (var group in uniqueGroups)
    {
        // Отримуємо дати занять для цієї групи, якщо немає – використовуємо пустий HashSet
        if (!scheduledDatesByGroup.TryGetValue(group.Id, out var scheduledDates))
        {
            scheduledDates = new HashSet<DateTime>();
        }

        // Підраховуємо кількість вільних днів (коли у групи немає занять)
        var freeDaysCount = allDates.Count(date => !scheduledDates.Contains(date));

        // За кожен вільний день додаємо 100 балів до оцінки якості розкладу
        score += freeDaysCount * 100;
    }

    return score;
}
