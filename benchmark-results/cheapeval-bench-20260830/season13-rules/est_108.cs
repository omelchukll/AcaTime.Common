facultySeason =>
{
    int score = 0;

    // Отримуємо всі розклади уроків для кожної групи і підгрупи
    var studentSchedules = facultySeason.GroupSubjects
        .SelectMany(gs => gs.Groups, (gs, group) => new { group.Id, group.SubgroupId, group.SubgroupVariantId, gs.ScheduleSlots })
        .GroupBy(x => new { x.Id, x.SubgroupId, x.SubgroupVariantId })
        .ToDictionary(
            g => g.Key,
            g => g.SelectMany(x => x.ScheduleSlots)
                  .GroupBy(s => s.Date.Date)
                  .ToDictionary(
                      d => d.Key,
                      d => d.Select(s => s.PairNumber).OrderBy(p => p).ToList()
                  )
        );

    // Проходимо по кожному студенту (представленому унікальною групою, підгрупою і варіантом)
    foreach (var student in studentSchedules)
    {
        var scheduleByDate = student.Value;

        // Перевіряємо кожен день, в який є заняття
        foreach (var daySchedule in scheduleByDate)
        {
            var pairs = daySchedule.Value;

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
    }

    return score;
}
