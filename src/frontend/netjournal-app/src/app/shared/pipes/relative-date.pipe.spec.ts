import { RelativeDatePipe } from './relative-date.pipe';

describe('RelativeDatePipe', () => {
  let pipe: RelativeDatePipe;

  beforeEach(() => {
    pipe = new RelativeDatePipe();
  });

  it('should create the pipe', () => {
    expect(pipe).toBeTruthy();
  });

  it('should return empty string for null/undefined', () => {
    expect(pipe.transform(null as any)).toBe('');
    expect(pipe.transform(undefined as any)).toBe('');
  });

  it('should return "just now" for less than 1 minute difference', () => {
    const now = new Date();
    const twoMinutesAgo = new Date(now.getTime() - 60000);
    const result = pipe.transform(twoMinutesAgo);
    // At exactly 1 minute it says "1 min ago", so test slightly less
    const justNow = new Date(now.getTime() - 30000);
    expect(pipe.transform(justNow)).toBe('just now');
  });

  it('should return minutes ago for less than 1 hour', () => {
    const now = new Date();
    const tenMinutesAgo = new Date(now.getTime() - 600000);
    const result = pipe.transform(tenMinutesAgo);
    expect(result).toBe('10 min ago');
  });

  it('should return hours ago for less than 24 hours', () => {
    const now = new Date();
    const threeHoursAgo = new Date(now.getTime() - 10800000);
    const result = pipe.transform(threeHoursAgo);
    expect(result).toBe('3 hours ago');
  });

  it('should return days ago for less than 7 days', () => {
    const now = new Date();
    const twoDaysAgo = new Date(now.getTime() - 172800000);
    const result = pipe.transform(twoDaysAgo);
    expect(result).toBe('2 days ago');
  });

  it('should return weeks ago for less than 5 weeks', () => {
    const now = new Date();
    const twoWeeksAgo = new Date(now.getTime() - 1209600000);
    const result = pipe.transform(twoWeeksAgo);
    expect(result).toBe('2 weeks ago');
  });

  it('should return months ago for less than 12 months', () => {
    const now = new Date();
    const threeMonthsAgo = new Date(now.getTime() - 7776000000);
    const result = pipe.transform(threeMonthsAgo);
    expect(result).toContain('month');
  });

  it('should return formatted date for more than 12 months', () => {
    const oldDate = new Date('2020-01-15');
    const result = pipe.transform(oldDate);
    expect(result).toMatch(/\d{4}/);
    expect(result).toMatch(/Jan/);
  });

  it('should return original string for invalid date', () => {
    expect(pipe.transform('not-a-date' as any)).toBe('not-a-date');
  });

  it('should handle string date input', () => {
    const result = pipe.transform('2026-06-01T00:00:00Z');
    expect(result).toBeTruthy();
    expect(result).not.toBe('');
  });

  it('should use plural for hours', () => {
    const now = new Date();
    const twoHoursAgo = new Date(now.getTime() - 7200000);
    const result = pipe.transform(twoHoursAgo);
    expect(result).toBe('2 hours ago');
  });

  it('should use singular for single unit', () => {
    const now = new Date();
    const oneHourAgo = new Date(now.getTime() - 3600000);
    expect(pipe.transform(oneHourAgo)).toBe('1 hour ago');

    const oneDayAgo = new Date(now.getTime() - 86400000);
    expect(pipe.transform(oneDayAgo)).toBe('1 day ago');

    const oneWeekAgo = new Date(now.getTime() - 604800000);
    expect(pipe.transform(oneWeekAgo)).toBe('1 week ago');
  });
});
