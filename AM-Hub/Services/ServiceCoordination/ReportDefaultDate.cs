namespace AMHub.Services.ServiceCoordination;

public static class ReportDefaultDate
{
    public static DateOnly TwoWorkingDaysBefore(DateOnly date)
    {
        for (var remaining = 2; remaining > 0;)
        {
            date = date.AddDays(-1);
            if (date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) remaining--;
        }
        return date;
    }
}
