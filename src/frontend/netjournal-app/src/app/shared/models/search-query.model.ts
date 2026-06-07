export interface ArticleSearchQuery {
  query?: string;
  companies?: string[];
  persons?: string[];
  countries?: string[];
  cities?: string[];
  events?: string[];
  tags?: string[];
  fromDate?: string;
  toDate?: string;
  page: number;
  pageSize: number;
}
