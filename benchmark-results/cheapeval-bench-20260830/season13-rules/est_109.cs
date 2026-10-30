facultySeason =>
{
    int score = 0;

    // Створюємо словник занять для кожного викладача, згрупованих за датою
    var scheduleByTeacher = facultySeason.GroupSubjects
        .Where(gs => gs.Teacher != null)
        .SelectMany(gs => gs.ScheduleSlots, (gs, slot) => new
        {
            TeacherId = gs.Teacher.Id,
            Date = slot.Date.Date,
            PairNumber = slot.PairNumber
        })
        .GroupBy(x => new { x.TeacherId, x.Date })
        .ToDictionary(
            g => g.Key,
            g => g.Select(x => x.PairNumber).Distinct().OrderBy(p => p).ToList()
        );

    // Перевіряємо кожен запис (викладач + дата)
    foreach (var entry in scheduleByTeacher)
    {
        var pairs = entry.Value; // Упорядкований список номерів пар у певний день

        for (int i = 0; i < pairs.Count - 1; i++)
        {
            int gap = pairs[i + 1] - pairs[i];

            if (gap == 2)
            {
                score -= 30; // Перерва на одну пару
            }
            else if (gap > 2)
            {
                score -= 100; // Перерва на дві або більше пари
            }
        }
    }

    return score;
}
