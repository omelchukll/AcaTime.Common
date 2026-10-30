facultySeason =>
{
    int score = 0;

    // Фільтруємо тільки предмети, які мають розподіл на підгрупи (SubgroupCount > 1)
    var groupSubjectsWithSubgroups = facultySeason.GroupSubjects
        .SelectMany(gs => gs.Groups, (gs, group) => new
        {
            GroupId = group.Id,
            SubgroupCount = group.SubgroupCount,
            ScheduleSlots = gs.ScheduleSlots
        })
        .Where(x => x.SubgroupCount > 1) // Виключаємо записи, де немає розподілу підгруп
        .ToList();

    // Групуємо заняття за датою та парою
    var scheduleByGroup = groupSubjectsWithSubgroups
        .SelectMany(g => g.ScheduleSlots, (g, slot) => new
        {
            g.GroupId,
            g.SubgroupCount,
            slot.PairNumber,
            slot.Date
        })
        .GroupBy(x => new { x.GroupId, x.Date.Date, x.PairNumber }) // Групуємо за групою, датою та номером пари
        .ToDictionary(
            g => g.Key,
            g => g.ToList()
        );

    // Перевіряємо кожну групу та кожне заняття на відповідність кількості підгруп
    foreach (var entry in scheduleByGroup)
    {
        var groupId = entry.Key.GroupId;
        var pairNumber = entry.Key.PairNumber;
        var date = entry.Key.Date;
        var subgroupCount = entry.Value.First().SubgroupCount; // Кількість підгруп для цього предмета

        // Унікальні підгрупи, що реально були присутні
        var uniqueSubgroups = entry.Value
            .Select(s => s.GroupId)
            .Distinct()
            .Count();

        if (uniqueSubgroups < subgroupCount)
        {
            // Якщо було менше підгруп, ніж передбачено – штрафуємо
            score -= 20;
        }
    }

    return score;
}
