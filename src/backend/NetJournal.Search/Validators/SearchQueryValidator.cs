using FluentValidation;
using NetJournal.Search.Application;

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

        RuleFor(x => x.FromDate)
            .Must(d => string.IsNullOrWhiteSpace(d) || DateTime.TryParse(d, out _))
            .WithMessage("FromDate must be a valid date format");

        RuleFor(x => x.ToDate)
            .Must(d => string.IsNullOrWhiteSpace(d) || DateTime.TryParse(d, out _))
            .WithMessage("ToDate must be a valid date format");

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

        RuleFor(x => x.FromDate)
            .Must(d => string.IsNullOrWhiteSpace(d) || DateTime.TryParse(d, out _))
            .WithMessage("FromDate must be a valid date format");

        RuleFor(x => x.ToDate)
            .Must(d => string.IsNullOrWhiteSpace(d) || DateTime.TryParse(d, out _))
            .WithMessage("ToDate must be a valid date format");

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

        RuleFor(x => x.FromDate)
            .Must(d => string.IsNullOrWhiteSpace(d) || DateTime.TryParse(d, out _))
            .WithMessage("FromDate must be a valid date format");

        RuleFor(x => x.ToDate)
            .Must(d => string.IsNullOrWhiteSpace(d) || DateTime.TryParse(d, out _))
            .WithMessage("ToDate must be a valid date format");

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

        RuleFor(x => x.FromDate)
            .Must(d => string.IsNullOrWhiteSpace(d) || DateTime.TryParse(d, out _))
            .WithMessage("FromDate must be a valid date format");

        RuleFor(x => x.ToDate)
            .Must(d => string.IsNullOrWhiteSpace(d) || DateTime.TryParse(d, out _))
            .WithMessage("ToDate must be a valid date format");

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
    }
}

internal static class SearchValidationLimits
{
    public static bool HaveAtMost50Values(string[]? values) => values is null || values.Length <= 50;
}
