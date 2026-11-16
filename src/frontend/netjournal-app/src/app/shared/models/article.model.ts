export interface Article {
  id: string;
  title: string;
  content: string;
  url: string;
  sourceName: string;
  sourceType: string;
  publishedAt: string | null;
  collectedAt: string;
  status: string;
  metadata: ArticleMetadata;
  createdAt: string;
  updatedAt: string;
}

/** JsonDocument payload returned by the Search API's Article entity. */
export interface ArticleMetadata {
  Companies?: string[];
  Persons?: string[];
  Countries?: string[];
  Cities?: string[];
  Events?: string[];
  EventDate?: string | null;
  Tags?: string[];
  [key: string]: unknown;
}

export interface SearchResult {
  hits: Article[];
  total: number;
  facets: SearchFacets;
}

export interface SearchFacets {
  companies: string[];
  persons: string[];
  countries: string[];
  cities: string[];
  events: string[];
  tags: string[];
  // Date drilldown facets (optional — older API responses stay typable).
  years?: number[];
  months?: number[];
  days?: number[];
}
