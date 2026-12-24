using FluentValidation;
using NetJournal.Search.Application;
using NetJournal.Shared.Application;

namespace NetJournal.Search.Validators;

public class SearchQueryValidator : AbstractValidator<ArticleSearchQuery>
{
    public SearchQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThan(0).WithMessage("Page must be greater than 0");
        RuleFor(x => x.PageSize).InclusiveBetween(1, 1000).WithMessage("PageSize must be between 1 and 1000");

        RuleFor(x => x.Query)
            .MaximumLength(300).WithMessage("Query must not exceed 300 characters")
            .Must(q => q == null || !q.Contains('\0')).WithMessage("Query must not contain null characters");

        RuleForEach(x => x.Companies).MaximumLength(100);
        RuleForEach(x => x.Persons).MaximumLength(100);
        RuleForEach(x => x.Countries).MaximumLength(100);
        RuleForEach(x => x.Cities).MaximumLength(100);
        RuleForEach(x => x.Events).MaximumLength(100);
        RuleForEach(x => x.Tags).MaximumLength(100);
        RuleFor(x => x.Companies).Must(SearchValidationLimits.HaveAtMost50Values);
        RuleFor(x => x.Persons).Must(SearchValidationLimits.HaveAtMost50Values);
        RuleFor(x => x.Countries).Must(SearchValidationLimits.HaveAtMost50Values);
        RuleFor(x => x.Cities).Must(SearchValidationLimits.HaveAtMost50Values);
        RuleFor(x => x.Events).Must(SearchValidationLimits.HaveAtMost50Values);
        RuleFor(x => x.Tags).Must(SearchValidationLimits.HaveAtMost50Values);

        DateDrilldownValidation.AddRules(this, x => x.Year, x => x.Month, x => x.Day);
    }
}

public class GetAllArticlesQueryValidator : AbstractValidator<GetAllArticlesQuery>
{
    public GetAllArticlesQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThan(0).WithMessage("Page must be greater than 0");
        RuleFor(x => x.PageSize).InclusiveBetween(1, 1000).WithMessage("PageSize must be between 1 and 1000");

        RuleFor(x => x.Query)
            .MaximumLength(300).WithMessage("Query must not exceed 300 characters")
            .Must(q => q == null || !q.Contains('\0')).WithMessage("Query must not contain null characters");

        RuleForEach(x => x.Companies).MaximumLength(100);
        RuleForEach(x => x.Persons).MaximumLength(100);
        RuleForEach(x => x.Countries).MaximumLength(100);
        RuleForEach(x => x.Cities).MaximumLength(100);
        RuleForEach(x => x.Events).MaximumLength(100);
        RuleForEach(x => x.Tags).MaximumLength(100);
        RuleFor(x => x.Companies).Must(SearchValidationLimits.HaveAtMost50Values);
        RuleFor(x => x.Persons).Must(SearchValidationLimits.HaveAtMost50Values);
        RuleFor(x => x.Countries).Must(SearchValidationLimits.HaveAtMost50Values);
        RuleFor(x => x.Cities).Must(SearchValidationLimits.HaveAtMost50Values);
        RuleFor(x => x.Events).Must(SearchValidationLimits.HaveAtMost50Values);
        RuleFor(x => x.Tags).Must(SearchValidationLimits.HaveAtMost50Values);

        DateDrilldownValidation.AddRules(this, x => x.Year, x => x.Month, x => x.Day);
    }
}

public class ArticleSearchRequestValidator : AbstractValidator<ArticleSearchRequest>
{
    public ArticleSearchRequestValidator()
    {
        RuleFor(x => x.Page).GreaterThan(0).WithMessage("Page must be greater than 0");
        RuleFor(x => x.PageSize).InclusiveBetween(1, 1000).WithMessage("PageSize must be between 1 and 1000");

        RuleFor(x => x.Query)
            .MaximumLength(300).WithMessage("Query must not exceed 300 characters")
            .Must(q => q == null || !q.Contains('\0')).WithMessage("Query must not contain null characters");

        RuleForEach(x => x.Companies).MaximumLength(100);
        RuleForEach(x => x.Persons).MaximumLength(100);
        RuleForEach(x => x.Countries).MaximumLength(100);
        RuleForEach(x => x.Cities).MaximumLength(100);
        RuleForEach(x => x.Events).MaximumLength(100);
        RuleForEach(x => x.Tags).MaximumLength(100);
        RuleFor(x => x.Companies).Must(SearchValidationLimits.HaveAtMost50Values);
        RuleFor(x => x.Persons).Must(SearchValidationLimits.HaveAtMost50Values);
        RuleFor(x => x.Countries).Must(SearchValidationLimits.HaveAtMost50Values);
        RuleFor(x => x.Cities).Must(SearchValidationLimits.HaveAtMost50Values);
        RuleFor(x => x.Events).Must(SearchValidationLimits.HaveAtMost50Values);
        RuleFor(x => x.Tags).Must(SearchValidationLimits.HaveAtMost50Values);

        DateDrilldownValidation.AddRules(this, x => x.Year, x => x.Month, x => x.Day);
    }
}

public class GetArticlesRequestValidator : AbstractValidator<GetArticlesRequest>
{
    public GetArticlesRequestValidator()
    {
        RuleFor(x => x.Page).GreaterThan(0).WithMessage("Page must be greater than 0");
        RuleFor(x => x.PageSize).InclusiveBetween(1, 1000).WithMessage("PageSize must be between 1 and 1000");

        RuleFor(x => x.Query)
            .MaximumLength(300).WithMessage("Query must not exceed 300 characters")
            .Must(q => q == null || !q.Contains('\0')).WithMessage("Query must not contain null characters");

        RuleForEach(x => x.Companies).MaximumLength(100);
        RuleForEach(x => x.Persons).MaximumLength(100);
        RuleForEach(x => x.Countries).MaximumLength(100);
        RuleForEach(x => x.Cities).MaximumLength(100);
        RuleForEach(x => x.Events).MaximumLength(100);
        RuleForEach(x => x.Tags).MaximumLength(100);
        RuleFor(x => x.Companies).Must(SearchValidationLimits.HaveAtMost50Values);
        RuleFor(x => x.Persons).Must(SearchValidationLimits.HaveAtMost50Values);
        RuleFor(x => x.Countries).Must(SearchValidationLimits.HaveAtMost50Values);
        RuleFor(x => x.Cities).Must(SearchValidationLimits.HaveAtMost50Values);
        RuleFor(x => x.Events).Must(SearchValidationLimits.HaveAtMost50Values);
        RuleFor(x => x.Tags).Must(SearchValidationLimits.HaveAtMost50Values);

        DateDrilldownValidation.AddRules(this, x => x.Year, x => x.Month, x => x.Day);
    }
}

internal static class SearchValidationLimits
{
    public static bool HaveAtMost50Values(string[]? values) => values is null || values.Length <= 50;

    // Date drilldown ranges (spec): null-allowed; year ∈ [1970, currentYear+1], month ∈ [1,12], day ∈ [1,31].
    public static bool ValidYear(int? year) => year is null || (year >= 1970 && year <= DateTime.UtcNow.Year + 1);
    public static bool ValidMonth(int? month) => month is null || month is >= 1 and <= 12;
    public static bool ValidDay(int? day) => day is null || day is >= 1 and <= 31;
}

/// <summary>
/// Shared date drilldown rules — one definition applied to all four validators
/// (SearchQueryValidator, GetAllArticlesQueryValidator, ArticleSearchRequestValidator,
/// GetArticlesRequestValidator) instead of 12 copies.
/// </summary>
internal static class DateDrilldownValidation
{
    public static void AddRules<T>(
        AbstractValidator<T> validator,
        System.Linq.Expressions.Expression<Func<T, int?>> year,
        System.Linq.Expressions.Expression<Func<T, int?>> month,
        System.Linq.Expressions.Expression<Func<T, int?>> day)
    {
        validator.RuleFor(year)
            .Must(SearchValidationLimits.ValidYear)
            .WithMessage("Year must be between 1970 and the next year");
        validator.RuleFor(month)
            .Must(SearchValidationLimits.ValidMonth)
            .WithMessage("Month must be between 1 and 12");
        validator.RuleFor(day)
            .Must(SearchValidationLimits.ValidDay)
            .WithMessage("Day must be between 1 and 31");
    }
}