export interface Article {
  id: string;
  title: string;
  content: string;
  url: string;
  sourceName: string;
  sourceType: string;
  publishedAt: string;
  collectedAt: string;
  status: string;
  metadata: Record<string, unknown>;
  companies?: string[];
  persons?: string[];
  countries?: string[];
  cities?: string[];
  events?: string[];
  tags?: string[];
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
}
