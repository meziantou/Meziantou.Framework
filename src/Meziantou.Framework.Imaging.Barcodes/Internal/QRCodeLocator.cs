using Meziantou.Framework.Barcodes;

namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// Locates the QR codes of a binary image from their finder patterns, samples their modules and decodes them:
/// <list type="bullet">
/// <item>standard QR codes: three finder patterns at the corners of a right isosceles triangle, and the bottom-right
/// alignment pattern for the perspective;</item>
/// <item>Micro QR codes: one finder pattern, whose orientation the corners of its outer ring give;</item>
/// <item>rMQR codes: the finder pattern and the finder sub-pattern of the opposite corner, whose corners give the
/// perspective.</item>
/// </list>
/// </summary>
internal static class QRCodeLocator
{
    /// <summary>Adds the symbols of a binary image to the results.</summary>
    /// <returns>
    /// Whether the image has the finder patterns and the timing patterns of a symbol that is not in the results, or a finder
    /// pattern with small modules.
    /// </returns>
    public static UnreadSymbols Locate(BinaryImage image, Func<QRCodeType, bool> isIncluded, List<QRCodeImageResult> results, int maximumResults, CancellationToken cancellationToken)
    {
        var finders = PatternFinder.Find(image, cancellationToken);
        var used = new bool[finders.Count];
        var unread = new List<PointD>();
        for (var i = 0; i < finders.Count; i++)
        {
            // Read in another binary image
            used[i] = IsInResult(results, finders[i].Point);
        }

        if (isIncluded(QRCodeType.Standard))
        {
            LocateStandard(image, finders, used, results, unread, maximumResults, cancellationToken);
        }

        if (isIncluded(QRCodeType.RMQR))
        {
            LocateSingleFinder(image, finders, used, results, unread, maximumResults, rmqr: true, cancellationToken);
        }

        if (isIncluded(QRCodeType.MicroQR))
        {
            LocateSingleFinder(image, finders, used, results, unread, maximumResults, rmqr: false, cancellationToken);
        }

        // A finder pattern next to the symbols that were read is the one of another symbol, that another threshold may give,
        // even when the noise leaves a single row that finds it
        var symbols = unread.Exists(point => !IsInResult(results, point)) || (results.Count > 0 && finders.Exists(finder => !IsGrain(image, finder) && IsSquare(image, finder) && !IsInResult(results, finder.Point)))
            ? UnreadSymbols.WithPatterns
            : UnreadSymbols.None;
        if (finders.Exists(finder => UnreadPattern.IsSmall(finder.ModuleSize) && !IsGrain(image, finder) && IsSquare(image, finder) && !IsInResult(results, finder.Point)))
        {
            symbols |= UnreadSymbols.WithSmallModules;
        }

        return symbols;
    }

    // Whether few rows find a pattern: it can be a finder pattern that the noise damages, or a texture
    private static bool IsWeak(BinaryImage image, PatternCenter finder)
    {
        // The grain of a photograph is a few pixels wide: one or two rows often find a pattern in it, that is rarely a
        // square in all the directions. The rows of an enlarged image are more accurate: two of them, before the enlargement,
        // are enough, or fewer for a square.
        var minimumRows = image.Enlargement is 1
            ? (finder.ModuleSize < 2 && finder.GetSquareness(image) < 1 ? 3 : 2)
            : (IsSquare(image, finder) ? 0 : 2 * image.Enlargement);
        return finder.Count < Math.Max(minimumRows, finder.ModuleSize * MinimumRowsPerModule);
    }

    // Whether a pattern looks like the concentric squares of a finder pattern in most directions. The edges of the smallest
    // patterns are measured to a large part of a module: more of their directions match by chance.
    private static bool IsSquare(BinaryImage image, PatternCenter finder) => finder.GetSquareness(image) >= finder.ModuleSize switch
    {
        < 2 => 0.875,
        < 3 => 0.7,
        _ => 0.6,
    };

    // A pattern of the grain of a photograph: a single row finds it, and its modules are a pixel or so wide
    private static bool IsGrain(BinaryImage image, PatternCenter finder) => finder.Count < Math.Max(2, image.Enlargement) && finder.ModuleSize < 2 * image.Enlargement;

    private static bool IsInResult(List<QRCodeImageResult> results, PointD point)
    {
        foreach (var result in results)
        {
            if (Geometry.IsInsideConvexPolygon(result.Corners, point))
                return true;
        }

        return false;
    }

    private static void LocateStandard(BinaryImage image, List<PatternCenter> finders, bool[] used, List<QRCodeImageResult> results, List<PointD> unread, int maximumResults, CancellationToken cancellationToken)
    {
        var triples = FindTriples(image, finders, cancellationToken);

        // The best triangles first; the textures of a photograph can give many finder-like patterns, and their triangles
        // are not all tried
        var attempts = 0;
        var maximumAttempts = 64 + (4 * Math.Min(finders.Count, MaximumFinders));
        var sampledModules = 0L;
        foreach (var (score, a, b, c) in triples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (results.Count >= maximumResults)
                return;

            if (used[a] || used[b] || used[c])
                continue;

            if (++attempts > maximumAttempts || sampledModules > MaximumSampledModules)
                return;

            var (topLeft, topRight, bottomLeft) = Orient(finders[a], finders[b], finders[c]);
            if (score >= DoubtfulScore && !HasTimingPatterns(image, topLeft, topRight, bottomLeft))
                continue;

            var result = TryDecodeStandard(image, topLeft, topRight, bottomLeft, ref sampledModules, out var hasTimingPatterns);
            if (result is null && !hasTimingPatterns && OrientInPerspective(topLeft, topRight, bottomLeft) is { } other)
            {
                attempts++;
                result = TryDecodeStandard(image, other.TopLeft, other.TopRight, other.BottomLeft, ref sampledModules, out var hasOtherTimingPatterns);
                hasTimingPatterns |= hasOtherTimingPatterns;
            }

            if (result is not null)
            {
                if (Add(results, result))
                {
                    used[a] = used[b] = used[c] = true;
                }
            }
            else if (hasTimingPatterns)
            {
                unread.Add(topLeft.Point);
            }
        }

        if (results.Count >= maximumResults)
            return;

        LocateStandardWithTwoFinders(image, finders, used, results, maximumResults, ref sampledModules, cancellationToken);
    }

    /// <summary>
    /// Finds the symbols whose third finder pattern is torn or hidden: the corners of the two other ones give the transform of
    /// the symbol, for each corner that can miss.
    /// </summary>
    private static void LocateStandardWithTwoFinders(BinaryImage image, List<PatternCenter> finders, bool[] used, List<QRCodeImageResult> results, int maximumResults, ref long sampledModules, CancellationToken cancellationToken)
    {
        // The patterns of a photograph, or of an image tiled with them, are not all paired
        const int MaximumCandidates = 12;
        List<int> candidates = [];
        foreach (var i in Enumerable.Range(0, finders.Count).OrderBy(index => IsSquare(image, finders[index]) ? 0 : 1))
        {
            if (candidates.Count == MaximumCandidates)
                break;

            // The square patterns are the first ones, and a pair needs one
            if (candidates.Count is 0 && !IsSquare(image, finders[i]))
                return;

            // As for a symbol that has only one finder pattern: the textures give patterns that few rows find
            if (!used[i] && !IsWeak(image, finders[i]) && finders[i].Count >= finders[i].ModuleSize * MinimumRowsPerModuleOfAPair && !IsInResult(results, finders[i].Point) && finders[i].GetOuterCorners(image) is not null)
            {
                candidates.Add(i);
            }
        }

        foreach (var a in candidates)
        {
            foreach (var b in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (results.Count >= maximumResults || sampledModules > MaximumSampledModules)
                    return;

                if (a == b || used[a] || used[b] || (!IsSquare(image, finders[a]) && !IsSquare(image, finders[b])) || !CanBeInSameSymbol(finders[a], finders[b]))
                    continue;

                if (TryDecodeWithTwoFinders(image, finders[a], finders[b], ref sampledModules) is { } result && Add(results, result))
                {
                    used[a] = used[b] = true;
                }
            }
        }
    }

    // The pair is tried in both orders: the first finder pattern is the top-left one, or the top-right one of a symbol without
    // a top-left one
    private static QRCodeImageResult? TryDecodeWithTwoFinders(BinaryImage image, PatternCenter first, PatternCenter second, ref long sampledModules)
    {
        const double MinimumTimingPatternScore = 0.85;
        var firstCorners = first.GetOuterCorners(image)!;
        var secondCorners = second.GetOuterCorners(image)!;
        var direction = Normalize(new PointD(second.X - first.X, second.Y - first.Y));
        var normal = new PointD(-direction.Y, direction.X);
        var moduleSize = Math.Sqrt(GetSide(firstCorners) * GetSide(secondCorners)) / 7;
        var distance = first.Point.DistanceTo(second.Point) / moduleSize;

        // Without the third finder pattern, a symbol is read up to about 45 degrees
        if (Math.Max(GetSide(firstCorners), GetSide(secondCorners)) > Math.Min(GetSide(firstCorners), GetSide(secondCorners)) * 1.6 || distance < 12)
            return null;

        for (var missing = 0; missing < 3; missing++)
        {
            // The directions of the rows and of the columns
            var (u, v) = missing switch
            {
                // From the top-right finder pattern to the bottom-left one: (-u + v) / √2
                0 => (new PointD(-(direction.X + normal.X), -(direction.Y + normal.Y)), new PointD(direction.X - normal.X, direction.Y - normal.Y)),

                // From the top-left one to the bottom-left one
                1 => (new PointD(-normal.X, -normal.Y), direction),

                // From the top-left one to the top-right one
                _ => (direction, normal),
            };
            if (PatternCorners.MatchToAxes(firstCorners, first.Point, u, v) is not { } firstMatched || PatternCorners.MatchToAxes(secondCorners, second.Point, u, v) is not { } secondMatched)
                continue;

            // Most of the pairs are not in the same symbol: the sides of their patterns are not along the line between them, or its diagonal
            if (!IsAlongPattern(firstMatched, direction, missing) || !IsAlongPattern(secondMatched, direction, missing))
                continue;

            PointD[]?[] finderCorners = missing switch
            {
                0 => [null, firstMatched, secondMatched],
                1 => [firstMatched, null, secondMatched],
                _ => [firstMatched, secondMatched, null],
            };
            var modules = (missing is 0 ? distance / Math.Sqrt(2) : distance) + 7;
            var version = (int)Math.Round((modules - 17) / 4, MidpointRounding.AwayFromZero);
            foreach (var delta in (ReadOnlySpan<int>)[0, -1, 1])
            {
                var candidate = version + delta;
                var size = 17 + (4 * candidate);
                if (candidate is < 1 or > 40 || FitToFinderCorners(finderCorners, size) is not { } transform || GetTimingPatternScore(image, transform, size, MinimumTimingPatternScore) < MinimumTimingPatternScore)
                    continue;

                transform = RefineWithAlignmentPatterns(image, transform, finderCorners, size, candidate);
                if (TryDecode(image, transform, size, candidate, ref sampledModules) is { } result)
                    return result;
            }
        }

        return null;

        static bool IsAlongPattern(PointD[] corners, PointD direction, int missing)
        {
            const double MinimumCosine = 0.93;
            var (from, to) = missing switch
            {
                0 => (corners[1], corners[3]),
                1 => (corners[0], corners[3]),
                _ => (corners[0], corners[1]),
            };
            return ((to.X - from.X) * direction.X) + ((to.Y - from.Y) * direction.Y) >= MinimumCosine * from.DistanceTo(to);
        }

        static double GetSide(PointD[] corners) => (corners[0].DistanceTo(corners[1]) + corners[1].DistanceTo(corners[2]) + corners[2].DistanceTo(corners[3]) + corners[3].DistanceTo(corners[0])) / 4;
    }

    /// <summary>
    /// Finds the triples of finder patterns that form a right isosceles triangle, the best ones first.
    /// </summary>
    /// <remarks>
    /// The patterns, their neighbors and the triples are all of them in an image of a hundred symbols or so. In an image tiled
    /// with patterns, where the triples would be the cube of the patterns, they are the most likely ones: the patterns that the
    /// most rows cross, their nearest neighbors, and the triangles with the best scores.
    /// </remarks>
    internal static List<(double Score, int A, int B, int C)> FindTriples(BinaryImage image, List<PatternCenter> finders, CancellationToken cancellationToken)
    {
        // The patterns, in the order they were found
        var candidates = Enumerable.Range(0, finders.Count).Where(index => !IsGrain(image, finders[index])).ToArray();
        if (candidates.Length > MaximumFinders)
        {
            candidates = [.. candidates.OrderByDescending(index => finders[index].Count).Take(MaximumFinders).Order()];
        }

        var neighbors = FindNeighbors(finders, candidates, cancellationToken);
        var triples = new List<(double Score, int A, int B, int C)>();
        var maximumScore = double.PositiveInfinity;
        var stamps = new int[candidates.Length];
        var isWeak = Array.ConvertAll(candidates, index => IsWeak(image, finders[index]));
        var isSquare = Array.ConvertAll(candidates, index => IsSquare(image, finders[index]));
        var penalties = Array.ConvertAll(candidates, index => 1 - finders[index].GetSquareness(image));
        for (var a = 0; a < candidates.Length; a++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var b in neighbors[a])
            {
                stamps[b] = a + 1;
            }

            foreach (var b in neighbors[a])
            {
                // One finder pattern of a symbol can be damaged: the triples of textures, the cube of their patterns, are left out
                var weakCount = (isWeak[a] ? 1 : 0) + (isWeak[b] ? 1 : 0);
                if (weakCount is 2)
                    continue;

                var damagedCount = (isWeak[a] || !isSquare[a] ? 1 : 0) + (isWeak[b] || !isSquare[b] ? 1 : 0);

                foreach (var c in neighbors[b])
                {
                    if (stamps[c] != a + 1 || (weakCount is 1 && isWeak[c]) || !CanBeRightIsosceles(finders[candidates[a]], finders[candidates[b]], finders[candidates[c]]))
                        continue;

                    if (GetTriangleScore(finders[candidates[a]], finders[candidates[b]], finders[candidates[c]]) is not { } score)
                        continue;

                    // The patterns that are not squares are the ones of the noise and of the textures, or of a symbol whose
                    // modules are drawn as dots
                    score += penalties[a] + penalties[b] + penalties[c];
                    if (damagedCount + (isWeak[c] || !isSquare[c] ? 1 : 0) >= 2)
                    {
                        if (weakCount is not 0 || Math.Min(finders[candidates[a]].Count, Math.Min(finders[candidates[b]].Count, finders[candidates[c]].Count)) < MinimumRowsOfADoubtfulPattern * image.Enlargement)
                            continue;

                        score += DoubtfulScore;
                    }

                    if (score > maximumScore)
                        continue;

                    triples.Add((score, candidates[a], candidates[b], candidates[c]));
                    if (triples.Count == 2 * MaximumTriples)
                    {
                        triples.Sort(CompareTriples);
                        triples.RemoveRange(MaximumTriples, triples.Count - MaximumTriples);
                        maximumScore = triples[^1].Score;
                    }
                }
            }
        }

        triples.Sort(CompareTriples);
        return triples;

        // The triples are in the order of their finder patterns: they break the ties of the scores, as a stable sort does
        static int CompareTriples((double Score, int A, int B, int C) x, (double Score, int A, int B, int C) y)
        {
            var order = x.Score.CompareTo(y.Score);
            if (order is 0)
            {
                order = x.A.CompareTo(y.A);
            }

            if (order is 0)
            {
                order = x.B.CompareTo(y.B);
            }

            return order is 0 ? x.C.CompareTo(y.C) : order;
        }
    }

    // The rows that cross the center of a finder pattern, 3 modules high, find it: the perspective, the rotation and the noise
    // leave fewer of them. The textures of a photograph give many patterns that a single row finds.
    private const double MinimumRowsPerModule = 0.5;

    // The triples of patterns that are not squares are tried after the other ones, when many rows find their patterns
    private const int MinimumRowsOfADoubtfulPattern = 3;
    private const double DoubtfulScore = 10;

    // The same, for the pairs of finder patterns, and for the symbols that have only one
    private const double MinimumRowsPerModuleOfAPair = 0.75;

    // The only finder pattern of a symbol: half of its directions, as the perspective, the blur and the noise damage the others
    private const double MinimumSquarenessOfASinglePattern = 0.5;

    // More than a thousand symbols in an image
    private const int MaximumFinders = 4096;

    // The triples kept: many more than those that are tried, as those of the symbols already read are left out
    private const int MaximumTriples = 1 << 16;

    // The modules sampled in an image: 500 symbols of the largest version, or 38,000 of the smallest one. The textures of a
    // photograph that pass the checks before the sampling take a hundredth of it.
    private const long MaximumSampledModules = 1 << 24;

    // The finder patterns followed by a timing pattern that are not the ones of an rMQR code: each one is searched for the
    // finder sub-pattern of the 32 sizes. The textures, and the other symbols of an image, rarely have more than a few.
    private const int MaximumFailedRMQRSearches = 128;

    // The same, for the searches without perspective, which are faster and find most of the rMQR codes
    private const int MaximumFailedFlatRMQRSearches = 512;

    // The triples looked at: all those of 350 patterns that can all be in the same symbol
    private const long MaximumTripleTests = 1 << 23;

    // The patterns after each one that can be in the same symbol, in order: the finder patterns of a symbol have the same module
    // size and are 7 to 240 modules apart along the legs of the triangle, about √2 times more along its hypotenuse: only these
    // pairs, with some slack, can be in a triple
    private static int[][] FindNeighbors(List<PatternCenter> finders, int[] candidates, CancellationToken cancellationToken)
    {
        // Count them first: the lists of all the pairs of an image tiled with patterns would take gigabytes
        var counts = new int[candidates.Length];
        var tests = 0L;
        for (var a = candidates.Length - 1; a >= 0; a--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var b = a + 1; b < candidates.Length; b++)
            {
                if (CanBeInSameSymbol(finders[candidates[a]], finders[candidates[b]]))
                {
                    counts[a]++;
                    tests += counts[b];
                }
            }
        }

        var maximumNeighbors = tests <= MaximumTripleTests ? int.MaxValue : Math.Max(1, (int)Math.Sqrt(MaximumTripleTests / candidates.Length));
        var neighbors = new int[candidates.Length][];
        var nearest = new List<(double Distance, int Index)>();
        for (var a = 0; a < candidates.Length; a++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            nearest.Clear();
            for (var b = a + 1; b < candidates.Length && nearest.Count < counts[a]; b++)
            {
                if (CanBeInSameSymbol(finders[candidates[a]], finders[candidates[b]]))
                {
                    nearest.Add((finders[candidates[a]].Point.DistanceTo(finders[candidates[b]].Point), b));
                }
            }

            if (nearest.Count > maximumNeighbors)
            {
                nearest.Sort();
                nearest.RemoveRange(maximumNeighbors, nearest.Count - maximumNeighbors);
                nearest.Sort(static (x, y) => x.Index.CompareTo(y.Index));
            }

            neighbors[a] = [.. nearest.Select(item => item.Index)];
        }

        return neighbors;
    }

    private static bool CanBeInSameSymbol(PatternCenter a, PatternCenter b)
    {
        if (Math.Max(a.ModuleSize, b.ModuleSize) > Math.Min(a.ModuleSize, b.ModuleSize) * MaximumModuleSizeRatio)
            return false;

        var modules = a.Point.DistanceTo(b.Point) / ((a.ModuleSize + b.ModuleSize) / 2);
        return modules is >= 6 and <= 400;
    }

    // How far the triangle of a symbol photographed at an angle can be from a right isosceles triangle: the farthest finder
    // patterns look smaller and closer to each other
    private const double MaximumModuleSizeRatio = 2.5;
    private const double MaximumLegDifference = 0.6;
    private const double MaximumHypotenuseDifference = 0.3;

    // A quick test, without a square root, that leaves out most of the triples GetTriangleScore refuses: legs within 60%, and an
    // hypotenuse within 30%, with a margin for the rounding
    private static bool CanBeRightIsosceles(PatternCenter a, PatternCenter b, PatternCenter c)
    {
        var ab = GetSquaredDistance(a, b);
        var bc = GetSquaredDistance(b, c);
        var ac = GetSquaredDistance(a, c);
        var hypotenuse = Math.Max(ab, Math.Max(bc, ac));
        var shortLeg = Math.Min(ab, Math.Min(bc, ac));
        var longLeg = ab + bc + ac - hypotenuse - shortLeg;
        return shortLeg >= longLeg * 0.159 && shortLeg + longLeg >= hypotenuse * 0.489 && shortLeg + longLeg <= hypotenuse * 1.691;

        static double GetSquaredDistance(PatternCenter x, PatternCenter y) => ((x.X - y.X) * (x.X - y.X)) + ((x.Y - y.Y) * (x.Y - y.Y));
    }

    // The lower the better: how far the triangle is from a right isosceles triangle, or null when it is too far
    private static double? GetTriangleScore(PatternCenter a, PatternCenter b, PatternCenter c)
    {
        if (Math.Max(a.ModuleSize, Math.Max(b.ModuleSize, c.ModuleSize)) > Math.Min(a.ModuleSize, Math.Min(b.ModuleSize, c.ModuleSize)) * MaximumModuleSizeRatio)
            return null;

        var (topLeft, topRight, bottomLeft) = Orient(a, b, c);
        var leg1 = topLeft.Point.DistanceTo(topRight.Point);
        var leg2 = topLeft.Point.DistanceTo(bottomLeft.Point);
        var hypotenuse = topRight.Point.DistanceTo(bottomLeft.Point);
        var moduleSize = GetTurnedModuleSize(topLeft, topRight, bottomLeft);
        if (leg1 / moduleSize < 7 || leg2 / moduleSize < 7 || leg1 / moduleSize > 240 || leg2 / moduleSize > 240)
            return null;

        var legRatio = Math.Abs(leg1 - leg2) / Math.Max(leg1, leg2);
        var hypotenuseRatio = Math.Abs(hypotenuse - Math.Sqrt((leg1 * leg1) + (leg2 * leg2))) / hypotenuse;
        if (legRatio > MaximumLegDifference || hypotenuseRatio > MaximumHypotenuseDifference)
            return null;

        return legRatio + hypotenuseRatio;
    }

    // The module size of a finder pattern is measured along a row and a column, which cross the pattern of a turned symbol
    // 1 / cos(angle) modules wide, up to 1.41 times at 45°. The legs of the triangle give the angle.
    private static double GetTurnedModuleSize(PatternCenter topLeft, PatternCenter topRight, PatternCenter bottomLeft)
    {
        var moduleSize = (topLeft.ModuleSize + topRight.ModuleSize + bottomLeft.ModuleSize) / 3;
        return moduleSize * (GetTiltCosine(topLeft, topRight) + GetTiltCosine(topLeft, bottomLeft)) / 2;

        // The cosine of the angle between a leg and the nearest axis of the image
        static double GetTiltCosine(PatternCenter from, PatternCenter to)
        {
            var dx = Math.Abs(to.X - from.X);
            var dy = Math.Abs(to.Y - from.Y);
            var length = Math.Sqrt((dx * dx) + (dy * dy));
            return length is 0 ? 1 : Math.Max(dx, dy) / length;
        }
    }

    // The top-left finder pattern is at the right angle, opposite the longest side; the top-right one follows it clockwise
    private static (PatternCenter TopLeft, PatternCenter TopRight, PatternCenter BottomLeft) Orient(PatternCenter a, PatternCenter b, PatternCenter c)
    {
        var ab = a.Point.DistanceTo(b.Point);
        var bc = b.Point.DistanceTo(c.Point);
        var ac = a.Point.DistanceTo(c.Point);
        var (corner, first, second) = bc >= ab && bc >= ac ? (a, b, c) : ac >= ab ? (b, a, c) : (c, a, b);

        // In the image, y goes down: the cross product is positive when the second point is clockwise from the first
        var cross = ((first.X - corner.X) * (second.Y - corner.Y)) - ((first.Y - corner.Y) * (second.X - corner.X));
        return cross > 0 ? (corner, first, second) : (corner, second, first);
    }

    // The perspective can make a leg of the triangle longer than its hypotenuse: when the longest leg is nearly as long, the
    // top-left finder pattern can also be the one opposite it. A flat symbol has legs of 0.71 times the hypotenuse.
    private static (PatternCenter TopLeft, PatternCenter TopRight, PatternCenter BottomLeft)? OrientInPerspective(PatternCenter topLeft, PatternCenter topRight, PatternCenter bottomLeft)
    {
        const double MinimumLegRatio = 0.85;
        var hypotenuse = topRight.Point.DistanceTo(bottomLeft.Point);
        var top = topLeft.Point.DistanceTo(topRight.Point);
        var left = topLeft.Point.DistanceTo(bottomLeft.Point);
        if (Math.Max(top, left) < hypotenuse * MinimumLegRatio)
            return null;

        // The same order around the triangle
        return top > left ? (bottomLeft, topLeft, topRight) : (topRight, bottomLeft, topLeft);
    }

    // Whether the modules between the finder patterns alternate, for one of the likely versions
    private static bool HasTimingPatterns(BinaryImage image, PatternCenter topLeft, PatternCenter topRight, PatternCenter bottomLeft)
    {
        const double MinimumScore = 0.75;
        var version = GetVersionFromCenters(topLeft, topRight, bottomLeft);
        for (var candidate = Math.Max(1, version - 1); candidate <= Math.Min(40, version + 1); candidate++)
        {
            var size = 17 + (4 * candidate);
            if (Homography.Create([new(3.5, 3.5), new(size - 3.5, 3.5), new(3.5, size - 3.5)], [topLeft.Point, topRight.Point, bottomLeft.Point]) is { } affine && GetTimingPatternScore(image, affine, size, MinimumScore) >= MinimumScore)
                return true;
        }

        return false;
    }

    // The finder patterns are 3.5 modules from the edges: their distance gives the number of modules, then the version
    private static int GetVersionFromCenters(PatternCenter topLeft, PatternCenter topRight, PatternCenter bottomLeft)
    {
        var moduleSize = GetTurnedModuleSize(topLeft, topRight, bottomLeft);
        var estimate = ((topLeft.Point.DistanceTo(topRight.Point) + topLeft.Point.DistanceTo(bottomLeft.Point)) / 2 / moduleSize) + 7;
        return (int)Math.Round((estimate - 17) / 4, MidpointRounding.AwayFromZero);
    }

    private static QRCodeImageResult? TryDecodeStandard(BinaryImage image, PatternCenter topLeft, PatternCenter topRight, PatternCenter bottomLeft, ref long sampledModules, out bool hasTimingPatterns)
    {
        // The modules between the finder patterns of different symbols can look like damaged timing patterns, not like intact ones
        const double IntactTimingPatternScore = 0.9;
        const double MinimumTimingPatternScore = 0.65;
        hasTimingPatterns = false;

        var version = GetVersionFromCenters(topLeft, topRight, bottomLeft);
        PointD[]?[]? finderCorners = null;
        Span<int> candidates = stackalloc int[8];
        var candidateCount = 0;
        var isVersionFromCorners = false;
        foreach (var delta in (ReadOnlySpan<int>)[0, -1, 1, -2, 2])
        {
            AddCandidate(candidates, ref candidateCount, version + delta);
        }

        for (var i = 0; i <= candidateCount; i++)
        {
            if (i == candidateCount)
            {
                // The mean size of the modules is not the one of a symbol photographed at an angle: the sides of the finder
                // patterns give the other versions to try, once
                finderCorners ??= GetFinderCorners(image, topLeft, topRight, bottomLeft);
                if (isVersionFromCorners || GetVersionFromCorners(finderCorners, topLeft, topRight, bottomLeft) is not { } versionFromCorners)
                    break;

                isVersionFromCorners = true;
                foreach (var delta in (ReadOnlySpan<int>)[0, -1, 1])
                {
                    AddCandidate(candidates, ref candidateCount, versionFromCorners + delta);
                }

                if (i == candidateCount)
                    break;
            }

            var candidate = candidates[i];
            var size = 17 + (4 * candidate);
            if (Homography.Create([new(3.5, 3.5), new(size - 3.5, 3.5), new(3.5, size - 3.5)], [topLeft.Point, topRight.Point, bottomLeft.Point]) is not { } affine)
                continue;

            // The timing patterns between the finder patterns alternate: a cheap check of the version, and of the triangle
            var score = GetTimingPatternScore(image, affine, size, MinimumTimingPatternScore);
            hasTimingPatterns |= score >= IntactTimingPatternScore;
            if (score >= MinimumTimingPatternScore)
            {
                // The bottom-right alignment pattern gives the perspective
                var transform = affine;
                if (candidate >= 2 && FindSquarePattern(image, affine, size - 6.5, size - 6.5, searchModules: 4) is { } alignment)
                {
                    transform = Homography.Create([new(3.5, 3.5), new(size - 3.5, 3.5), new(3.5, size - 3.5), new(size - 6.5, size - 6.5)], [topLeft.Point, topRight.Point, bottomLeft.Point, alignment]) ?? affine;
                }

                if (TryDecode(image, transform, size, candidate, ref sampledModules) is { } result)
                    return result;
            }

            // In a photograph taken at an angle, the centers of the finder patterns do not give the perspective: their
            // corners do, and the alignment patterns
            finderCorners ??= GetFinderCorners(image, topLeft, topRight, bottomLeft);
            if (FitToFinderCorners(finderCorners, size) is { } fitted && GetTimingPatternScore(image, fitted, size, MinimumTimingPatternScore) is >= MinimumTimingPatternScore and var fittedScore)
            {
                hasTimingPatterns |= fittedScore >= IntactTimingPatternScore;
                fitted = RefineWithAlignmentPatterns(image, fitted, finderCorners, size, candidate);
                if (TryDecode(image, fitted, size, candidate, ref sampledModules) is { } fittedResult)
                    return fittedResult;
            }
        }

        foreach (var candidate in candidates[..candidateCount])
        {
            if (TryDecodeCurved(image, topLeft, topRight, bottomLeft, finderCorners, candidate, ref sampledModules, ref hasTimingPatterns) is { } result)
                return result;
        }

        return null;

        static void AddCandidate(Span<int> candidates, ref int count, int version)
        {
            if (version is >= 1 and <= 40 && !candidates[..count].Contains(version))
            {
                candidates[count++] = version;
            }
        }
    }

    // The sides of the finder patterns along a leg of the triangle give the size of the modules at its two ends. In
    // perspective, their geometric mean is the size that gives the number of modules between them.
    private static int? GetVersionFromCorners(PointD[]?[] finderCorners, PatternCenter topLeft, PatternCenter topRight, PatternCenter bottomLeft)
    {
        if (finderCorners is not [{ } topLeftCorners, { } topRightCorners, { } bottomLeftCorners])
            return null;

        var columns = topLeft.Point.DistanceTo(topRight.Point) / Math.Sqrt(GetWidth(topLeftCorners) * GetWidth(topRightCorners));
        var rows = topLeft.Point.DistanceTo(bottomLeft.Point) / Math.Sqrt(GetHeight(topLeftCorners) * GetHeight(bottomLeftCorners));
        return (int)Math.Round((((columns + rows) / 2 * 7) + 7 - 17) / 4, MidpointRounding.AwayFromZero);

        static double GetWidth(PointD[] corners) => (corners[0].DistanceTo(corners[1]) + corners[3].DistanceTo(corners[2])) / 2;
        static double GetHeight(PointD[] corners) => (corners[0].DistanceTo(corners[3]) + corners[1].DistanceTo(corners[2])) / 2;
    }

    // A symbol that is not flat: its timing patterns are curves between the finder patterns
    private static QRCodeImageResult? TryDecodeCurved(BinaryImage image, PatternCenter topLeft, PatternCenter topRight, PatternCenter bottomLeft, PointD[]?[]? finderCorners, int version, ref long sampledModules, ref bool hasTimingPatterns)
    {
        if (finderCorners is not [{ } topLeftCorners, { } topRightCorners, { } bottomLeftCorners])
            return null;

        var size = 17 + (4 * version);
        if (CurvedGrid.FollowTimingPattern(image, topLeftCorners, topRightCorners, size) is not { } timingRow ||
            CurvedGrid.FollowTimingPattern(image, Transpose(topLeftCorners), Transpose(bottomLeftCorners), size) is not { } timingColumn)
        {
            return null;
        }

        hasTimingPatterns = true;
        var alignmentPositions = version is 1 ? [] : GetAlignmentPatternPositions(version);

        // The perspective of a symbol near the camera first, then none: the corners of the finder patterns of a curved symbol
        // can give a wrong one
        ReadOnlySpan<Homography?> planes =
        [
            FitToFinderCorners(finderCorners, size),
            Homography.Create([new(3.5, 3.5), new(size - 3.5, 3.5), new(3.5, size - 3.5)], [topLeft.Point, topRight.Point, bottomLeft.Point]),
        ];
        foreach (var plane in planes)
        {
            if (plane is null)
                continue;

            var grid = CurvedGrid.Create(plane.Value, timingRow, timingColumn, alignmentPositions, (center, right, down, searchModules) => FindSquarePattern(image, center, right, down, searchModules));
            if (TryDecode(image, grid.Transform, size, version, ref sampledModules) is { } result)
                return result;

            if (TryDecodeWrinkled(image, grid, finderCorners, timingRow, timingColumn, size, version, ref sampledModules) is { } wrinkledResult)
                return wrinkledResult;
        }

        return null;

        static PointD[] Transpose(PointD[] corners) => [corners[0], corners[3], corners[2], corners[1]];
    }

    // A symbol that bends in several directions: each module is found from the ones around it, from the finder patterns and the
    // timing patterns
    private static QRCodeImageResult? TryDecodeWrinkled(BinaryImage image, CurvedGrid grid, PointD[]?[] finderCorners, PointD[] timingRow, PointD[] timingColumn, int size, int version, ref long sampledModules)
    {
        // The modules around each one are looked at
        const int Cost = 16;
        sampledModules += Cost * size * size;
        using var mesh = new ModuleMesh(size, size);
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                mesh.SetCenter(row, column, grid.Transform(column + 0.5, row + 0.5), isKnown: false);
            }
        }

        ReadOnlySpan<(int Column, int Row)> origins = [(0, 0), (size - 7, 0), (0, size - 7)];
        for (var i = 0; i < origins.Length; i++)
        {
            if (Homography.Create([new(0, 0), new(7, 0), new(7, 7), new(0, 7)], finderCorners[i]) is not { } finder)
                return null;

            for (var row = 0; row < 7; row++)
            {
                for (var column = 0; column < 7; column++)
                {
                    mesh.SetCenter(origins[i].Row + row, origins[i].Column + column, finder.Transform(column + 0.5, row + 0.5), isKnown: true);
                }
            }
        }

        for (var i = 7; i < size - 7; i++)
        {
            mesh.SetCenter(6, i, timingRow[i], isKnown: true);
            mesh.SetCenter(i, 6, timingColumn[i], isKnown: true);
        }

        mesh.Grow(image);
        return TryDecode(image, mesh.Transform, size, version, ref sampledModules);
    }

    // A Micro QR or rMQR code that is not flat: each module is found from the ones around it, from the finder pattern and the
    // timing patterns of the edges. Without the one of the left edge, its modules follow the direction of the finder pattern.
    private static QRCodeImageResult? TryDecodeCurved(BinaryImage image, PointD[] finderCorners, PointD[] top, PointD[]? left, PointD v, int height, int width, QRCodeType type)
    {
        if (Homography.Create([new(0, 0), new(7, 0), new(7, 7), new(0, 7)], finderCorners) is not { } finder)
            return null;

        using var mesh = new ModuleMesh(height, width);
        for (var row = 0; row < height; row++)
        {
            var offset = left is null ? new PointD(row * v.X, row * v.Y) : new PointD(left[row].X - left[0].X, left[row].Y - left[0].Y);
            for (var column = 0; column < width; column++)
            {
                var isInFinder = row < 7 && column < 7;
                var center = isInFinder ? finder.Transform(column + 0.5, row + 0.5) : new PointD(top[column].X + offset.X, top[column].Y + offset.Y);
                mesh.SetCenter(row, column, center, isKnown: isInFinder || row is 0 || (column is 0 && left is not null));
            }
        }

        mesh.Grow(image);
        var modules = Sample(image, mesh.Transform, height, width);
        if (QRCodeDecoder.TryDecode(modules, out var result) && HasData(result) && result.Type == type)
            return new QRCodeImageResult(result, GetCorners(mesh.Transform, height, width));

        return null;
    }

    // The centers of the modules of an edge, from the corners of the finder pattern and the dark modules of the timing pattern
    private static PointD[] GetEdgeModules(PointD[] finderCorners, List<PointD> source, List<PointD> destination, int length)
    {
        var corner = finderCorners[0];
        var next = finderCorners[1];
        var last = finderCorners[3];
        List<(double Position, PointD Point)> points = [];
        for (var i = 0; i < 7; i += 6)
        {
            var along = (i + 0.5) / 7;
            points.Add((i, new PointD(corner.X + (along * (next.X - corner.X)) + ((last.X - corner.X) / 14), corner.Y + (along * (next.Y - corner.Y)) + ((last.Y - corner.Y) / 14))));
        }

        for (var i = 4; i < source.Count; i++)
        {
            points.Add((source[i].X - 0.5, destination[i]));
        }

        // After the last module found, the line goes on in the same direction
        var result = new PointD[length];
        var segment = 0;
        for (var i = 0; i < length; i++)
        {
            while (segment < points.Count - 2 && i > points[segment + 1].Position)
            {
                segment++;
            }

            var (from, to) = (points[segment], points[segment + 1]);
            var position = (i - from.Position) / (to.Position - from.Position);
            result[i] = new PointD(from.Point.X + (position * (to.Point.X - from.Point.X)), from.Point.Y + (position * (to.Point.Y - from.Point.Y)));
        }

        return result;
    }

    private static QRCodeImageResult? TryDecode(BinaryImage image, Homography transform, int size, int version, ref long sampledModules)
    {
        sampledModules += size * size;
        return TryDecode(Sample(image, transform, size, size), transform.Transform, size, version);
    }

    private static QRCodeImageResult? TryDecode(BinaryImage image, Func<double, double, PointD> transform, int size, int version, ref long sampledModules)
    {
        sampledModules += size * size;
        return TryDecode(Sample(image, transform, size, size), transform, size, version);
    }

    private static QRCodeImageResult? TryDecode(bool[,] modules, Func<double, double, PointD> transform, int size, int version)
    {
        if (QRCodeDecoder.TryDecode(modules, out var result) && HasData(result) && result.Type is QRCodeType.Standard && result.Version == version)
            return new QRCodeImageResult(result, GetCorners(transform, size, size));

        return null;
    }

    // A symbol of an image holds some text; an empty one is a misread. The modules sampled from the textures of a
    // photograph, or from the data of another symbol, can be corrected into a symbol whose data starts with the
    // terminator (ISO/IEC 18004, 7.4.9): only 3 or 4 zero bits, and the padding after it is not checked.
    // The text starts with the application indicator, which is not data.
    private static bool HasData(QRCodeDecodeResult result) => result.Text.Length > (result.ApplicationIndicator?.Length ?? 0);

    // The outer corners of the finder patterns, in the order (-, -), (+, -), (+, +), (-, +) along the axes of the symbol
    private static PointD[]?[] GetFinderCorners(BinaryImage image, PatternCenter topLeft, PatternCenter topRight, PatternCenter bottomLeft)
    {
        var u = Normalize(new PointD(topRight.X - topLeft.X, topRight.Y - topLeft.Y));
        var v = Normalize(new PointD(bottomLeft.X - topLeft.X, bottomLeft.Y - topLeft.Y));
        var result = new PointD[]?[3];
        PatternCenter[] finders = [topLeft, topRight, bottomLeft];
        for (var i = 0; i < 3; i++)
        {
            if (finders[i].GetOuterCorners(image) is { } corners)
            {
                result[i] = PatternCorners.MatchToAxes(corners, finders[i].Point, u, v);
            }
        }

        return result;
    }

    private static PointD Normalize(PointD vector)
    {
        var length = Math.Sqrt((vector.X * vector.X) + (vector.Y * vector.Y));
        return length < 1e-9 ? vector : new PointD(vector.X / length, vector.Y / length);
    }

    // The transform that fits the corners of the finder patterns; two of them are needed: 8 points for 8 unknowns
    private static Homography? FitToFinderCorners(PointD[]?[] finderCorners, int size)
    {
        var (source, destination) = GetFinderCornerPairs(finderCorners, size);
        return source.Count < 8 ? null : Homography.Fit([.. source], [.. destination]);
    }

    private static (List<PointD> Source, List<PointD> Destination) GetFinderCornerPairs(PointD[]?[] finderCorners, int size)
    {
        var source = new List<PointD>();
        var destination = new List<PointD>();
        ReadOnlySpan<(double Column, double Row)> origins = [(0, 0), (size - 7, 0), (0, size - 7)];
        for (var i = 0; i < 3; i++)
        {
            if (finderCorners[i] is not { } corners)
                continue;

            var (column, row) = origins[i];
            source.AddRange([new(column, row), new(column + 7, row), new(column + 7, row + 7), new(column, row + 7)]);
            destination.AddRange(corners);
        }

        return (source, destination);
    }

    // The alignment patterns, where the transform puts them; each one found corrects the transform around it
    private static Homography RefineWithAlignmentPatterns(BinaryImage image, Homography transform, PointD[]?[] finderCorners, int size, int version)
    {
        if (version < 2)
            return transform;

        var (source, destination) = GetFinderCornerPairs(finderCorners, size);
        var positions = GetAlignmentPatternPositions(version);

        // The only alignment pattern is far from the finder patterns, whose corners put it less accurately
        var searchModules = positions.Count is 2 ? 4 : 2;
        var found = 0;
        foreach (var row in positions)
        {
            foreach (var column in positions)
            {
                // There are none where the finder patterns are
                if ((row == 6 && column == 6) || (row == 6 && column == size - 7) || (row == size - 7 && column == 6))
                    continue;

                if (FindSquarePattern(image, transform, column + 0.5, row + 0.5, searchModules) is { } alignment)
                {
                    source.Add(new PointD(column + 0.5, row + 0.5));
                    destination.Add(alignment);
                    found++;
                }
            }
        }

        return found > 0 ? Homography.Fit([.. source], [.. destination]) ?? transform : transform;
    }

    // ISO/IEC 18004, Annex E: the rows and columns of the centers of the alignment patterns, evenly spaced from 6 to size - 7
    private static List<int> GetAlignmentPatternPositions(int version)
    {
        var count = (version / 7) + 2;
        var size = 17 + (4 * version);
        var step = version is 32 ? 26 : (((version * 4) + (count * 2) + 1) / ((count * 2) - 2)) * 2;
        var positions = new List<int> { 6 };
        for (var position = size - 7; positions.Count < count; position -= step)
        {
            positions.Insert(1, position);
        }

        return positions;
    }

    // The share of the modules of the timing patterns (row and column 6, between the finder patterns) that alternate, or 0 when it
    // is less than the minimum
    private static double GetTimingPatternScore(BinaryImage image, Homography transform, int size, double minimumScore)
    {
        var count = 2 * (size - 16);
        var maximumMismatches = (int)(count * (1 - minimumScore)) + 1;
        while (GetScore(maximumMismatches) < minimumScore)
        {
            maximumMismatches--;
        }

        // Most of the triangles of a texture have as many mismatches as matches: half of the modules are enough
        var mismatches = 0;
        for (var i = 8; i < size - 8; i++)
        {
            var expected = i % 2 is 0;
            mismatches += image.IsDark(transform.Transform(i + 0.5, 6.5)) != expected ? 1 : 0;
            mismatches += image.IsDark(transform.Transform(6.5, i + 0.5)) != expected ? 1 : 0;
            if (mismatches > maximumMismatches)
                return 0;
        }

        return GetScore(mismatches);

        double GetScore(int mismatches) => (count - mismatches) / (double)count;
    }

    // Micro QR and rMQR codes: one finder pattern, the orientation from its corners
    private static void LocateSingleFinder(BinaryImage image, List<PatternCenter> finders, bool[] used, List<QRCodeImageResult> results, List<PointD> unread, int maximumResults, bool rmqr, CancellationToken cancellationToken)
    {
        var remainingSearches = MaximumFailedRMQRSearches;
        var remainingFlatSearches = MaximumFailedFlatRMQRSearches;
        for (var i = 0; i < finders.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (results.Count >= maximumResults)
                return;

            // The only finder pattern of the symbol
            if (used[i] || IsWeak(image, finders[i]) || finders[i].GetSquareness(image) < MinimumSquarenessOfASinglePattern)
                continue;

            // Symbols do not overlap: a finder-like pattern in the modules of a symbol already read (its data can draw one) is
            // not the finder pattern of a Micro QR or rMQR code, even if the modules around it decode as one
            var finder = finders[i];
            if (IsInResult(results, finder.Point))
                continue;

            if (TryDecodeSingleFinder(image, finder, rmqr, ref remainingSearches, ref remainingFlatSearches, out var hasTimingPattern) is { } symbol)
            {
                used[i] |= Add(results, symbol);
            }
            else if (hasTimingPattern)
            {
                unread.Add(finder.Point);
            }
        }
    }

    private static QRCodeImageResult? TryDecodeSingleFinder(BinaryImage image, PatternCenter finder, bool rmqr, ref int remainingSearches, ref int remainingFlatSearches, out bool hasTimingPattern)
    {
        hasTimingPattern = false;

        // The middle of the outer ring first: the spread of the ink does not move it. The outer edge is farther from the center:
        // in a photograph where the modules are a few pixels wide, it can be more accurate.
        var (angle, moduleSize, outerModuleSize) = EstimateOrientation(image, finder);
        foreach (var size in (ReadOnlySpan<double>)[moduleSize, outerModuleSize])
        {
            for (var quarter = 0; quarter < 4; quarter++)
            {
                var u = new PointD(Math.Cos(angle + (quarter * Math.PI / 2)), Math.Sin(angle + (quarter * Math.PI / 2)));
                if ((rmqr ? TryDecodeRMQR(image, finder.Point, u, size, ref remainingFlatSearches, ref hasTimingPattern) : TryDecodeMicroQR(image, finder.Point, u, size, ref hasTimingPattern)) is { } result)
                    return result;
            }
        }

        return rmqr ? TryDecodeRMQRInPerspective(image, finder, ref remainingSearches, ref hasTimingPattern) : TryDecodeMicroQRInPerspective(image, finder, ref hasTimingPattern);
    }

    private static QRCodeImageResult? TryDecodeMicroQR(BinaryImage image, PointD finder, PointD u, double moduleSize, ref bool hasTimingPattern)
    {
        // The finder pattern is at the top left: the symbol extends along u and v from 3.5 modules before its center.
        // A mirrored symbol is the transpose, which the decoder reads.
        var v = new PointD(-u.Y, u.X);
        var transform = CreateTransform(finder, u, v, moduleSize);

        // The timing patterns of row 0 and column 0 continue the finder pattern: dark at the even modules from 8. Most of
        // the finder-like patterns of a photograph are not followed by them.
        var timing = CountTimingMatches(image, transform, 8, 11, row: true) + CountTimingMatches(image, transform, 8, 11, row: false);
        if (timing < 5)
            return null;

        hasTimingPattern |= timing is 6;
        return TryDecodeMicroQR(image, transform);
    }

    private static QRCodeImageResult? TryDecodeMicroQR(BinaryImage image, Homography transform)
    {
        // The modules of a smaller symbol are a corner of a larger one, which can decode as a valid symbol: try the largest
        // size first, among the sizes whose timing patterns run to the edge of the symbol (the quiet zone ends them), then
        // the other sizes, whose timing patterns may be damaged (the decoder does not read them)
        Span<bool> timingMatches = stackalloc bool[4];
        for (var size = 17; size >= 11; size -= 2)
        {
            var mismatches = (2 * (size - 11)) - CountTimingMatches(image, transform, 11, size, row: true) - CountTimingMatches(image, transform, 11, size, row: false);
            timingMatches[(size - 11) / 2] = mismatches <= 1;
        }

        foreach (var matchingTiming in (ReadOnlySpan<bool>)[true, false])
        {
            for (var size = 17; size >= 11; size -= 2)
            {
                if (timingMatches[(size - 11) / 2] != matchingTiming)
                    continue;

                var modules = Sample(image, transform, size, size);
                if (QRCodeDecoder.TryDecode(modules, out var result) && HasData(result) && result.Type is QRCodeType.MicroQR && result.Version == (size - 9) / 2)
                    return new QRCodeImageResult(result, GetCorners(transform, size, size));
            }
        }

        return null;
    }

    /// <summary>
    /// Decodes a Micro QR code photographed at an angle, whose sides are not at right angles: the corners of the finder
    /// pattern give the directions of the sides, and the timing patterns of the top and left edges, up to the ends of the
    /// symbol, give the perspective.
    /// </summary>
    private static QRCodeImageResult? TryDecodeMicroQRInPerspective(BinaryImage image, PatternCenter finder, ref bool hasTimingPattern)
    {
        const int MaximumSize = 17;

        // The dark modules 8 and 10 of the timing patterns of the smallest symbol, 11 modules wide
        const int MinimumFollowedModules = 2;
        if (FindSingleFinderCorners(image, finder) is not { } corners)
            return null;

        var finderCorners = new PointD[4];
        var transposedCorners = new PointD[4];
        for (var first = 0; first < 4; first++)
        {
            // Top-left, top-right, bottom-right, bottom-left. A mirrored symbol is the transpose, which the decoder reads.
            for (var k = 0; k < 4; k++)
            {
                finderCorners[k] = corners[(first + k) % 4];
                transposedCorners[k] = corners[(first + 4 - k) % 4];
            }

            var v = GetModuleVectors(finderCorners).V;
            var (source, destination) = FollowTimingPattern(image, finderCorners, MaximumSize);
            if (source.Count - 4 < MinimumFollowedModules)
                continue;

            var (columnSource, columnDestination) = FollowTimingPattern(image, transposedCorners, MaximumSize);
            if (columnSource.Count - 4 < MinimumFollowedModules)
                continue;

            // The corners of the finder pattern are in both lists
            PointD[] allSource = [.. source, .. columnSource.Skip(4).Select(point => new PointD(point.Y, point.X))];
            PointD[] allDestination = [.. destination, .. columnDestination.Skip(4)];
            if (Homography.Fit(allSource, allDestination) is { } transform)
            {
                var timing = CountTimingMatches(image, transform, 8, 11, row: true) + CountTimingMatches(image, transform, 8, 11, row: false);
                hasTimingPattern |= timing is 6;
                if (timing >= 5 && TryDecodeMicroQR(image, transform) is { } result)
                    return result;
            }

            // The timing patterns end at the edges of the symbol. The largest size first, as for a flat symbol.
            var last = (int)Math.Max(source[^1].X, columnSource[^1].X);
            for (var size = MaximumSize; size >= 11; size -= 2)
            {
                if (last < size && last >= size - 3 &&
                    TryDecodeCurved(image, finderCorners, GetEdgeModules(finderCorners, source, destination, size), GetEdgeModules(transposedCorners, columnSource, columnDestination, size), v, size, size, QRCodeType.MicroQR) is { } curved)
                {
                    return curved;
                }
            }
        }

        return null;
    }

    // The corners of the finder pattern of a symbol that has only one. The rows that cross the center of a finder pattern, 3
    // modules high, find it: the textures of a photograph, and the data of other symbols, give patterns that a single row finds.
    private static PointD[]? FindSingleFinderCorners(BinaryImage image, PatternCenter finder)
    {
        return finder.Count < finder.ModuleSize * 0.75 ? null : PatternCorners.Find(image, finder.Point, finder.ModuleSize, transitions: 3);
    }

    // The size of a module along the rows and the columns, from the top-left, top-right, bottom-right and bottom-left corners
    // of a finder pattern
    private static (PointD U, PointD V) GetModuleVectors(PointD[] finderCorners)
    {
        var (a, b, c, d) = (finderCorners[0], finderCorners[1], finderCorners[2], finderCorners[3]);
        return (new PointD((b.X - a.X + c.X - d.X) / 14, (b.Y - a.Y + c.Y - d.Y) / 14), new PointD((d.X - a.X + c.X - b.X) / 14, (d.Y - a.Y + c.Y - b.Y) / 14));
    }

    private static QRCodeImageResult? TryDecodeRMQR(BinaryImage image, PointD finder, PointD u, double moduleSize, ref int remainingSearches, ref bool hasTimingPattern)
    {
        foreach (var mirror in (ReadOnlySpan<int>)[1, -1])
        {
            var v = new PointD(-u.Y * mirror, u.X * mirror);
            var estimate = CreateTransform(finder, u, v, moduleSize);

            // The timing pattern of the top edge continues the finder pattern: dark at the even modules from 8 (the
            // narrowest symbols are 27 modules wide, their alignment pattern is further)
            var timing = CountTimingMatches(image, estimate, 8, 16, row: true);
            if (timing < 6)
                continue;

            hasTimingPattern |= timing is 8;
            if (remainingSearches is 0)
                continue;

            foreach (var (height, width) in RMQRSizes)
            {
                // The finder sub-pattern is at the bottom-right corner, its center 2.5 modules from the edges
                var predicted = estimate.Transform(width - 2.5, height - 2.5);
                if (predicted.X < -moduleSize || predicted.Y < -moduleSize || predicted.X > image.Width + moduleSize || predicted.Y > image.Height + moduleSize)
                    continue;

                if (FindSquarePattern(image, estimate, width - 2.5, height - 2.5, searchModules: 2) is not { } subFinder)
                    continue;

                // The finder pattern and the finder sub-pattern give the scale and the rotation: (dx + i dy) m u = S - F
                var dx = width - 6.0;
                var dy = (height - 6.0) * mirror;
                var sx = subFinder.X - finder.X;
                var sy = subFinder.Y - finder.Y;
                var denominator = (dx * dx) + (dy * dy);
                var mu = new PointD(((sx * dx) + (sy * dy)) / denominator, ((sy * dx) - (sx * dy)) / denominator);
                var scale = Math.Sqrt((mu.X * mu.X) + (mu.Y * mu.Y));
                if (Math.Abs(scale - moduleSize) > moduleSize * 0.3)
                    continue;

                var refinedU = new PointD(mu.X / scale, mu.Y / scale);
                var refinedV = new PointD(-refinedU.Y * mirror, refinedU.X * mirror);
                var transform = CreateTransform(finder, refinedU, refinedV, scale);
                var modules = Sample(image, transform, height, width);
                if (QRCodeDecoder.TryDecode(modules, out var result) && HasData(result) && result.Type is QRCodeType.RMQR)
                    return new QRCodeImageResult(result, GetCorners(transform, height, width));
            }

            remainingSearches--;
        }

        return null;
    }

    /// <summary>
    /// Decodes an rMQR code photographed at an angle, whose sides are not at right angles: the corners of the finder pattern
    /// give the directions of the sides, the timing pattern of the top edge leads to the finder sub-pattern, and the corners
    /// of both patterns give the perspective.
    /// </summary>
    private static QRCodeImageResult? TryDecodeRMQRInPerspective(BinaryImage image, PatternCenter finder, ref int remainingSearches, ref bool hasTimingPattern)
    {
        const int MaximumWidth = 139;
        const int MinimumFollowedModules = 4;
        if (FindSingleFinderCorners(image, finder) is not { } corners)
            return null;

        var finderCorners = new PointD[4];
        foreach (var mirror in (ReadOnlySpan<int>)[1, 3])
        {
            for (var first = 0; first < 4; first++)
            {
                // Top-left, top-right, bottom-right, bottom-left
                for (var k = 0; k < 4; k++)
                {
                    finderCorners[k] = corners[(first + (k * mirror)) % 4];
                }

                var (u, v) = GetModuleVectors(finderCorners);
                var estimate = CreateTransform(finder.Point, u, v, moduleSize: 1);
                var timing = CountTimingMatches(image, estimate, 8, 16, row: true);

                // The timing pattern is up to 139 modules long: its modules, followed one by one, correct the directions, and
                // the size of the modules, which are smaller the farther they are
                var (source, destination) = FollowTimingPattern(image, finderCorners, MaximumWidth);
                var isFollowed = source.Count - 4 >= MinimumFollowedModules;
                if (timing < 6 && !isFollowed)
                    continue;

                hasTimingPattern |= timing is 8;
                if (remainingSearches is 0)
                    continue;

                if (isFollowed && Homography.Fit([.. source], [.. destination]) is { } followed)
                {
                    estimate = followed;
                }

                foreach (var (height, width) in RMQRSizes)
                {
                    if (FindSquarePattern(image, estimate, width - 2.5, height - 2.5, searchModules: 4) is not { } subFinder ||
                        FitToRMQRPatterns(image, source, destination, subFinder, u, v, finder.ModuleSize, height, width) is not { } transform ||
                        CountTimingMatches(image, transform, 8, width, row: true) < (width - 8) * 0.7)
                    {
                        continue;
                    }

                    var modules = Sample(image, transform, height, width);
                    if (QRCodeDecoder.TryDecode(modules, out var result) && HasData(result) && result.Type is QRCodeType.RMQR)
                        return new QRCodeImageResult(result, GetCorners(transform, height, width));
                }

                // The last dark modules of the timing pattern are in the corner pattern of the top-right corner
                if (isFollowed)
                {
                    var lastColumn = (int)source[^1].X;
                    foreach (var (height, width) in RMQRSizes)
                    {
                        if (lastColumn < width && lastColumn >= width - 7 &&
                            TryDecodeCurved(image, finderCorners, GetEdgeModules(finderCorners, source, destination, width), left: null, v, height, width, QRCodeType.RMQR) is { } curved)
                        {
                            return curved;
                        }
                    }
                }

                remainingSearches--;
            }
        }

        return null;
    }

    // The corners of the finder pattern and the centers of the dark modules of the timing pattern of the top edge, from the
    // center of the last module of the finder pattern on this edge. Each module corrects the position of the next ones: its
    // middle along the edge, and its side next to the quiet zone.
    private static (List<PointD> Source, List<PointD> Destination) FollowTimingPattern(BinaryImage image, PointD[] finderCorners, int maximumWidth)
    {
        const int Window = 8;
        if (Homography.Create([new(0, 0), new(7, 0), new(7, 7), new(0, 7)], finderCorners) is not { } finder)
            return ([], []);

        // The modules next to the finder pattern have the size of its nearest side: in perspective, it is not the mean size
        var start = finder.Transform(6.5, 0.5);
        var next = finder.Transform(7.5, 0.5);
        var below = finder.Transform(6.5, 1.5);
        var u = new PointD(next.X - start.X, next.Y - start.Y);
        var v = new PointD(below.X - start.X, below.Y - start.Y);
        List<PointD> source = [new(0, 0), new(7, 0), new(7, 7), new(0, 7)];
        List<PointD> destination = [.. finderCorners];
        Span<PointD> positions = stackalloc PointD[maximumWidth];
        positions[6] = start;
        var step = u;
        var misses = 0;
        for (var column = 7; column < maximumWidth && misses < 3; column++)
        {
            var position = new PointD(positions[column - 1].X + step.X, positions[column - 1].Y + step.Y);
            positions[column] = position;
            if (image.IsDark(position) != (column % 2 is 0))
            {
                misses++;
                continue;
            }

            if (column % 2 is not 0)
                continue;

            misses = 0;
            var before = GetDarkLength(image, position, new PointD(-step.X, -step.Y));
            var after = GetDarkLength(image, position, step);
            var outside = GetDarkLength(image, position, new PointD(-v.X, -v.Y));

            // An alignment pattern is 3 modules wide: it does not give the middle of a module
            if (before + after > 1.6 || outside > 1.1)
                continue;

            var along = (after - before) / 2;
            var across = 0.5 - outside;
            position = new PointD(position.X + (along * step.X) + (across * v.X), position.Y + (along * step.Y) + (across * v.Y));
            positions[column] = position;
            source.Add(new PointD(column + 0.5, 0.5));
            destination.Add(position);

            var first = Math.Max(6, column - Window);
            step = new PointD((position.X - positions[first].X) / (column - first), (position.Y - positions[first].Y) / (column - first));
        }

        return (source, destination);
    }

    // The distance from a dark point to the first light one along a direction, in lengths of the direction, 2 at most
    private static double GetDarkLength(BinaryImage image, PointD from, PointD direction)
    {
        const double Step = 1 / 16d;
        var length = Step;
        while (length < 2 && image.IsDark(from.X + (direction.X * length), from.Y + (direction.Y * length)))
        {
            length += Step;
        }

        return length - (Step / 2);
    }

    private static Homography? FitToRMQRPatterns(BinaryImage image, List<PointD> patternSource, List<PointD> patternDestination, PointD subFinder, PointD u, PointD v, double moduleSize, int height, int width)
    {
        List<PointD> source = [.. patternSource, new(width - 2.5, height - 2.5)];
        List<PointD> destination = [.. patternDestination, subFinder];

        // The inner edge of the dark ring of the finder sub-pattern, a square of 3 modules: the modules of the data touch its
        // outer edge
        if (PatternCorners.Find(image, subFinder, moduleSize, transitions: 2) is { } corners && PatternCorners.MatchToAxes(corners, subFinder, u, v) is { } subFinderCorners)
        {
            source.AddRange([new(width - 4, height - 4), new(width - 1, height - 4), new(width - 1, height - 1), new(width - 4, height - 1)]);
            destination.AddRange(subFinderCorners);
        }

        return Homography.Fit([.. source], [.. destination]);
    }

    // The modules of row 0 (or column 0) from `start` to `end` (excluded) that match a timing pattern dark at the even modules
    private static int CountTimingMatches(BinaryImage image, Homography transform, int start, int end, bool row)
    {
        var matches = 0;
        for (var i = start; i < end; i++)
        {
            var point = row ? transform.Transform(i + 0.5, 0.5) : transform.Transform(0.5, i + 0.5);
            if (image.IsDark(point) == (i % 2 is 0))
            {
                matches++;
            }
        }

        return matches;
    }

    private static readonly (int Height, int Width)[] RMQRSizes =
    [
        (7, 43), (7, 59), (7, 77), (7, 99), (7, 139),
        (9, 43), (9, 59), (9, 77), (9, 99), (9, 139),
        (11, 27), (11, 43), (11, 59), (11, 77), (11, 99), (11, 139),
        (13, 27), (13, 43), (13, 59), (13, 77), (13, 99), (13, 139),
        (15, 43), (15, 59), (15, 77), (15, 99), (15, 139),
        (17, 43), (17, 59), (17, 77), (17, 99), (17, 139),
    ];

    // The module (column, row) is at the finder pattern center, 3.5 modules from the top-left corner, plus the offsets along u and v
    private static Homography CreateTransform(PointD finder, PointD u, PointD v, double moduleSize)
    {
        PointD At(double column, double row) => new(
            finder.X + ((column - 3.5) * moduleSize * u.X) + ((row - 3.5) * moduleSize * v.X),
            finder.Y + ((column - 3.5) * moduleSize * u.Y) + ((row - 3.5) * moduleSize * v.Y));

        return Homography.Create([new(0, 0), new(10, 0), new(0, 10)], [At(0, 0), At(10, 0), At(0, 10)])!.Value;
    }

    /// <summary>
    /// Estimates the orientation of a finder pattern: its outer ring is the farthest from the center at its corners, at 45°
    /// from the sides. Returns the angle of a side, the size of the modules from the middle of the outer ring, and their size
    /// from its outer edge.
    /// </summary>
    private static (double Angle, double ModuleSize, double OuterModuleSize) EstimateOrientation(BinaryImage image, PatternCenter finder)
    {
        Span<double> scores = stackalloc double[90];
        var bestScore = double.MinValue;
        for (var degrees = 0; degrees < scores.Length; degrees++)
        {
            var angle = degrees * Math.PI / 180;
            var score = 0d;
            for (var k = 0; k < 4; k++)
            {
                score += GetRingRadius(image, finder, angle + (Math.PI / 4) + (k * Math.PI / 2)).Outer;
            }

            scores[degrees] = score;
            bestScore = Math.Max(bestScore, score);
        }

        // Several angles around the corners have about the same score when the modules are a few pixels wide: their middle is
        // the angle of the corners. The angles are modulo 90°, so they are averaged as directions 4 times as large.
        var (sumX, sumY) = (0d, 0d);
        for (var degrees = 0; degrees < scores.Length; degrees++)
        {
            if (scores[degrees] >= bestScore - finder.ModuleSize)
            {
                var angle = degrees * Math.PI / 45;
                var weight = scores[degrees] - bestScore + finder.ModuleSize;
                sumX += weight * Math.Cos(angle);
                sumY += weight * Math.Sin(angle);
            }
        }

        var bestAngle = Math.Atan2(sumY, sumX) / 4;

        // The outer ring is 2.5 to 3.5 modules from the center: when the ink spreads, its outer edge moves away from the center
        // and its inner edge towards it, so the middle of the ring gives the size of the modules. The outer edge alone would
        // extrapolate the spread over the symbol.
        var sides = 0d;
        var outerSides = 0d;
        for (var k = 0; k < 4; k++)
        {
            var (inner, outer) = GetRingRadius(image, finder, bestAngle + (k * Math.PI / 2));
            sides += (inner + outer) / 2;
            outerSides += outer;
        }

        return (bestAngle, sides / 4 / 3, outerSides / 4 / 3.5);
    }

    // The distances from the center to the inside and to the outside of the outer dark ring along a direction. An edge is
    // between two samples of the ray.
    private static (double Inner, double Outer) GetRingRadius(BinaryImage image, PatternCenter finder, double angle)
    {
        var step = Math.Max(0.25, finder.ModuleSize / 8);
        var dx = Math.Cos(angle) * step;
        var dy = Math.Sin(angle) * step;
        var transitions = 0;
        var inner = 0d;
        var dark = true;
        for (var i = 1; i * step < finder.ModuleSize * 7; i++)
        {
            var isDark = image.IsDark(finder.X + (dx * i), finder.Y + (dy * i));
            if (isDark == dark)
                continue;

            dark = isDark;
            transitions++;
            if (transitions == 2)
            {
                inner = (i - 0.5) * step;
            }
            else if (transitions == 3)
            {
                return (inner, (i - 0.5) * step);
            }
        }

        return (0, 0);
    }

    /// <summary>
    /// Finds a 5x5 pattern of a dark ring, a light ring and a dark center module (an alignment pattern, or the finder
    /// sub-pattern of an rMQR code) around a module position, with the axes of a transform.
    /// </summary>
    private static PointD? FindSquarePattern(BinaryImage image, Homography transform, double column, double row, int searchModules)
    {
        var origin = transform.Transform(column, row);
        var right = transform.Transform(column + 1, row);
        var down = transform.Transform(column, row + 1);
        var ux = new PointD(right.X - origin.X, right.Y - origin.Y);
        var uy = new PointD(down.X - origin.X, down.Y - origin.Y);
        return FindSquarePattern(image, origin, ux, uy, searchModules);
    }

    // The same, around a point of the image, with the vectors of a module along a row and along a column
    private static PointD? FindSquarePattern(BinaryImage image, PointD origin, PointD ux, PointD uy, int searchModules)
    {
        const int MinimumScore = 23;

        // The light modules between the dark ones: an even area of the image misses enough of them after a few modules
        ReadOnlySpan<(sbyte A, sbyte B, bool IsDark)> modules =
        [
            (0, 0, true), (-1, 0, false), (-2, 0, true), (1, 0, false), (2, 0, true), (0, -1, false), (0, -2, true), (0, 1, false), (0, 2, true),
            (-1, -1, false), (-2, -2, true), (1, 1, false), (2, 2, true), (1, -1, false), (2, -2, true), (-1, 1, false), (-2, 2, true),
            (-1, -2, true), (1, -2, true), (-1, 2, true), (1, 2, true), (-2, -1, true), (-2, 1, true), (2, -1, true), (2, 1, true),
        ];
        Span<PointD> offsets = stackalloc PointD[25];
        for (var i = 0; i < modules.Length; i++)
        {
            var (a, b, _) = modules[i];
            offsets[i] = new PointD((a * ux.X) + (b * uy.X), (a * ux.Y) + (b * uy.Y));
        }

        // The positions of the middle row of the search, that the other rows move
        var steps = searchModules * 4;
        Span<PointD> columns = stackalloc PointD[(2 * steps) + 1];
        for (var i = 0; i < columns.Length; i++)
        {
            var du = i - steps;
            columns[i] = new PointD(origin.X + (du / 4.0 * ux.X), origin.Y + (du / 4.0 * ux.Y));
        }

        var best = 0;
        PointD? bestPosition = null;
        var bestDistance = double.MaxValue;

        // The position of the transform first: it is often the exact one, and no other can be better than all its modules
        if (CountMisses(origin, modules, offsets, 25 - MinimumScore) is var originMisses and <= 25 - MinimumScore)
        {
            if (originMisses is 0)
                return origin;

            (best, bestPosition, bestDistance) = (25 - originMisses, origin, 0);
        }

        for (var dv = -steps; dv <= steps; dv++)
        {
            var rowX = dv / 4.0 * uy.X;
            var rowY = dv / 4.0 * uy.Y;
            for (var i = 0; i < columns.Length; i++)
            {
                // Only a nearer position can replace the one that has all the modules
                var distance = ((i - steps) * (i - steps)) + (dv * dv);
                if (best is 25 && distance >= bestDistance)
                    continue;

                // Only a position that scores at least 23, and at least the best score, can be the result: the others are
                // left as soon as they miss too many modules
                var center = new PointD(columns[i].X + rowX, columns[i].Y + rowY);
                var maximumMisses = 25 - Math.Max(MinimumScore, best);
                var misses = CountMisses(center, modules, offsets, maximumMisses);
                if (misses > maximumMisses)
                    continue;

                var score = 25 - misses;
                if (score > best || (score == best && distance < bestDistance))
                {
                    best = score;
                    bestPosition = center;
                    bestDistance = distance;
                }
            }
        }

        return best >= MinimumScore ? bestPosition : null;

        int CountMisses(PointD center, ReadOnlySpan<(sbyte A, sbyte B, bool IsDark)> modules, ReadOnlySpan<PointD> offsets, int maximumMisses)
        {
            var misses = 0;
            for (var module = 0; module < modules.Length && misses <= maximumMisses; module++)
            {
                var offset = offsets[module];
                if (image.IsDark(center.X + offset.X, center.Y + offset.Y) != modules[module].IsDark)
                {
                    misses++;
                }
            }

            return misses;
        }
    }

    // The matrix is valid until the next call
    private static bool[,] Sample(BinaryImage image, Homography transform, int height, int width)
    {
        var modules = image.GetModuleBuffer(height, width);

        // The symbol is almost always inside the image: its pixels are then read without checking each position
        if (transform.IsInside(width, height, image.Width, image.Height))
        {
            var pixels = image.Pixels;
            var indexes = new int[width];
            for (var row = 0; row < height; row++)
            {
                transform.GetPixelIndexes(row + 0.5, image.Width, indexes);
                for (var column = 0; column < indexes.Length; column++)
                {
                    modules[row, column] = pixels[indexes[column]] is not 0;
                }
            }

            return modules;
        }

        for (var row = 0; row < height; row++)
        {
            for (var column = 0; column < width; column++)
            {
                modules[row, column] = image.IsDark(transform.Transform(column + 0.5, row + 0.5));
            }
        }

        return modules;
    }

    // The same, for the transforms of the symbols that are not flat
    private static bool[,] Sample(BinaryImage image, Func<double, double, PointD> transform, int height, int width)
    {
        var modules = image.GetModuleBuffer(height, width);
        for (var row = 0; row < height; row++)
        {
            for (var column = 0; column < width; column++)
            {
                var point = transform(column + 0.5, row + 0.5);
                modules[row, column] = image.IsDark(point.X, point.Y);
            }
        }

        return modules;
    }

    private static PointD[] GetCorners(Homography transform, int height, int width) => GetCorners(transform.Transform, height, width);

    private static PointD[] GetCorners(Func<double, double, PointD> transform, int height, int width)
    {
        return [transform(0, 0), transform(width, 0), transform(width, height), transform(0, height)];
    }

    // A symbol found twice (from other finder patterns, or in the inverted image) is one result
    private static bool Add(List<QRCodeImageResult> results, QRCodeImageResult result)
    {
        var center = GetCenter(result.Corners);
        foreach (var existing in results)
        {
            if (existing.Result.Text == result.Result.Text && GetCenter(existing.Corners).DistanceTo(center) < existing.Corners[0].DistanceTo(existing.Corners[2]) / 2)
                return false;
        }

        results.Add(result);
        return true;
    }

    private static PointD GetCenter(IReadOnlyList<PointD> corners)
    {
        return new PointD(corners.Average(corner => corner.X), corners.Average(corner => corner.Y));
    }
}
