namespace Linkbase.Domains.Climbing;

// Climbing's vocabularies. Records keep them in their props as snake_case text (SnakeCaseEnumConverter): GradeSystem.UkTrad
// is "uk_trad". No table has a column of these, so the DbContext doesn't register them.

public enum AreaKind { Country, Region, Area }

public enum GradeSystem
{
    UkTrad, UkTech, French, Yds, Font, V, Ewbank, Uiaa, Australian, Nordic, Alpine, Scrambling, ViaFerrata, Ice, Other,
}

public enum Discipline { Trad, Sport, Boulder, Winter, Alpine, Other }

public enum AscentStyle { Lead, Onsight, Flash, Redpoint, Send, Hangdog, Second, TopRope, Solo, Dnf, Other }

public enum DatePrecision { Day, Month, Year }
