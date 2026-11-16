export interface ArticleSearchQuery {
  query?: string;
  companies?: string[];
  persons?: string[];
  countries?: string[];
  cities?: string[];
  events?: string[];
  tags?: string[];
  // Date drilldown (UTC) — replaced the removed fromDate/toDate range.
  year?: number;
  month?: number;
  day?: number;
  page: number;
  pageSize: number;
}
