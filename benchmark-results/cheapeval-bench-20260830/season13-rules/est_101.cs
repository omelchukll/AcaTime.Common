facultySeason =>
{
    int score = 0;

    // Отримуємо список унікальних викладачів
    var teachers = facultySeason.GroupSubjects
        .Select(gs => gs.Teacher)
        .Where(t => t != null) // Відкидаємо можливі null-викладачі
        .DistinctBy(t => t.Id)
        .ToList();

    // Створюємо словник занять для кожного викладача, згрупованих за датою
    var scheduleByTeacher = facultySeason.GroupSubjects
        .Where(gs => gs.Teacher != null)
        .SelectMany(gs => gs.ScheduleSlots, (gs, slot) => new
        {
            TeacherId = gs.Teacher.Id,
            Date = slot.Date.Date
        })
        .GroupBy(x => x.TeacherId)
        .ToDictionary(
            g => g.Key,
            g => g.Select(x => x.Date).Distinct().ToHashSet()
        );

    // Генеруємо список всіх дат у межах сезону
    var allDates = Enumerable.Range(0, (facultySeason.EndSeason - facultySeason.BeginSeason).Days + 1)
        .Select(d => facultySeason.BeginSeason.AddDays(d).Date)
        .ToList();

    // Перевіряємо кожного викладача
    foreach (var teacher in teachers)
    {
        if (!scheduleByTeacher.TryGetValue(teacher.Id, out var scheduledDates))
        {
            scheduledDates = new HashSet<DateTime>(); // Якщо у викладача взагалі немає занять
        }

        // Рахуємо кількість вільних днів
        int freeDaysCount = allDates.Count(date => !scheduledDates.Contains(date));

        // Додаємо 100 балів за кожен вільний день
        score += freeDaysCount * 50;
    }

    return score;
}
