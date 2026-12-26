namespace DupDetector.Core;

public static partial class Engine
{
    // One node represents an already byte-verified set. Keep only a compact
    // fingerprint and successful comparisons, never decoded bitmaps.
    private sealed class Family(List<Photo> files)
    {
        internal List<Photo> Files { get; } = files;
        internal Photo Representative => Files[0];
        internal Fingerprint? Print { get; set; }
        internal Dictionary<int, VisualVerdict> Matches { get; } = [];
        internal int Comparisons { get; set; }
        internal bool Uncertain { get; set; }
    }

    // Vision.Candidate permits an aspect difference of 2% and up to ten
    // levels per mean colour channel. Neighbouring bins cover these bounds.
    private readonly record struct Bin(int Aspect, int R, int G, int B)
    {
        internal static Bin For(Fingerprint f) =>
            new((int)Math.Floor(Math.Log(f.Aspect) * 40), f.Red / 11, f.Green / 11, f.Blue / 11);

        internal IEnumerable<Bin> Neighbours()
        {
            for (int a = Aspect - 1; a <= Aspect + 1; a++)
            for (int r = R - 1; r <= R + 1; r++)
            for (int g = G - 1; g <= G + 1; g++)
            for (int b = B - 1; b <= B + 1; b++)
                yield return new(a, r, g, b);
        }
    }

    private static Fingerprint ReadPrint(Photo photo, CancellationToken token)
    {
        using var paths = new Paths();
        using var file = Open(paths.Hold(Path.GetDirectoryName(photo.Path)!), photo);
        var stamp = Native.ChangeStamp(file.SafeFileHandle);
        var fingerprint = Vision.Read(file, token);
        Check(file, photo);
        if (Native.ChangeStamp(file.SafeFileHandle) != stamp)
            throw new IOException("Picture changed during decoding.");
        return fingerprint;
    }

    private static VisualVerdict ComparePictures(Photo first, Photo second, CancellationToken token)
    {
        using var paths = new Paths();
        using var a = Open(paths.Hold(Path.GetDirectoryName(first.Path)!), first);
        using var b = Open(paths.Hold(Path.GetDirectoryName(second.Path)!), second);
        var stampA = Native.ChangeStamp(a.SafeFileHandle);
        var stampB = Native.ChangeStamp(b.SafeFileHandle);
        var verdict = Vision.Compare(a, b, token);
        Check(a, first);
        Check(b, second);
        if (Native.ChangeStamp(a.SafeFileHandle) != stampA || Native.ChangeStamp(b.SafeFileHandle) != stampB)
            throw new IOException("Picture changed during comparison.");
        return verdict;
    }

    private static List<MatchGroup> VisualGroups(List<List<Photo>> exact, List<string> issues,
        Action<string>? progress, CancellationToken token)
    {
        // Keep dense collections (e.g. thousands of frames of a static scene)
        // bounded. Affected visual matches are always left for manual review.
        const int maxCandidates = 1024;
        const int maxComparisons = 32;
        var families = exact.Select(files => new Family(files)).ToArray();
        var index = new Dictionary<Bin, List<int>>();
        var crowded = new HashSet<Bin>();
        bool limited = false;

        for (int i = 0; i < families.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var current = families[i];
            var photo = current.Representative;
            progress?.Invoke($"Examining picture {i + 1:N0} of {families.Length:N0} — {photo.Path}");
            try
            {
                current.Print = ReadPrint(photo, token);
                for (int k = 0; k < current.Files.Count; k++)
                    current.Files[k] = current.Files[k] with { Info = current.Print.Info };
            }
            catch (Exception e) when (Recoverable(e))
            {
                issues.Add($"{photo.Path} — Exact matching only. {e.Message}");
                continue;
            }

            var bin = Bin.For(current.Print);
            int candidates = 0;
            foreach (var neighbour in bin.Neighbours())
            {
                if (!index.TryGetValue(neighbour, out var previous)) continue;
                if (previous.Count > maxCandidates - candidates)
                {
                    crowded.Add(neighbour);
                    limited = current.Uncertain = true;
                    continue;
                }
                candidates += previous.Count;
                foreach (int j in previous)
                {
                    token.ThrowIfCancellationRequested();
                    var other = families[j];
                    if (!Vision.Candidate(current.Print, other.Print!)) continue;
                    if (current.Comparisons >= maxComparisons || other.Comparisons >= maxComparisons)
                    {
                        limited = current.Uncertain = other.Uncertain = true;
                        continue;
                    }
                    current.Comparisons++;
                    other.Comparisons++;
                    try
                    {
                        progress?.Invoke($"Comparing pictures — {photo.Path}");
                        var verdict = ComparePictures(other.Representative, photo, token);
                        if (verdict is not (VisualVerdict.Strong or VisualVerdict.Review)) continue;
                        current.Matches.Add(j, verdict);
                        other.Matches.Add(i, verdict);
                    }
                    catch (Exception e) when (Recoverable(e))
                    {
                        current.Uncertain = other.Uncertain = true;
                        issues.Add($"{photo.Path} — Could not compare with {other.Representative.Path}. {e.Message}");
                    }
                }
            }
            if (!index.TryGetValue(bin, out var bucket)) index.Add(bin, bucket = []);
            bucket.Add(i);
        }

        if (limited)
            issues.Add("Some pictures had too many possible matches. Affected visual groups need review. Scan smaller folders to check more pairs.");
        foreach (var bin in crowded)
            foreach (int i in index[bin]) families[i].Uncertain = true;
        return AssembleGroups(families, token);
    }

    // Complete-link grouping. A-B and B-C cannot imply A-C. A competing
    // match outside a group makes the choice ambiguous, even if all internal
    // pairs are strong. The ordinal path order is the deterministic tie-break.
    private static List<MatchGroup> AssembleGroups(Family[] families, CancellationToken token)
    {
        var groups = new List<MatchGroup>();
        var taken = new bool[families.Length];
        for (int i = 0; i < families.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (taken[i]) continue;
            taken[i] = true;
            var members = new List<int> { i };
            foreach (int j in families[i].Matches.OrderByDescending(pair => pair.Value == VisualVerdict.Strong)
                         .ThenBy(pair => pair.Key).Select(pair => pair.Key))
            {
                if (taken[j] || !members.All(k => families[j].Matches.ContainsKey(k))) continue;
                taken[j] = true;
                members.Add(j);
            }

            bool visual = members.Count > 1;
            if (!visual && families[i].Files.Count == 1) continue;
            bool review = members.Any(k =>
            {
                var family = families[k];
                return family.Matches.Count != members.Count - 1 ||
                    family.Matches.Values.Contains(VisualVerdict.Review) || (visual && family.Uncertain);
            });
            var files = members.SelectMany(k => families[k].Files).OrderBy(p => p.Path, StringComparer.Ordinal);
            groups.Add(MatchGroup.Scanned(files, visual, review));
        }
        return groups;
    }
}
