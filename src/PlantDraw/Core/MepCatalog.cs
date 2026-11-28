using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;

namespace PlantDraw.Core
{
    public sealed class MepSystemItem
    {
        public long Id { get; set; }
        public string Name { get; set; }

        public override string ToString()
        {
            return Name ?? string.Empty;
        }
    }

    public sealed class MepTypeItem
    {
        public long Id { get; set; }
        public string Name { get; set; }
        public DuctProfileKind Profile { get; set; } = DuctProfileKind.Rectangular;

        public string DisplayName
        {
            get
            {
                string tag = Profile == DuctProfileKind.Round
                    ? "Round"
                    : Profile == DuctProfileKind.Oval
                        ? "Oval"
                        : "Rect";
                return string.IsNullOrEmpty(Name) ? tag : Name + " [" + tag + "]";
            }
        }

        public override string ToString()
        {
            return Name ?? string.Empty;
        }
    }

    /// <summary>Selected MEP routing parameters passed from the UI into segment creation.</summary>
    public sealed class MepSegmentOptions
    {
        public long PipeSystemTypeId { get; set; } = -1;
        public long PipeTypeId { get; set; } = -1;
        public double PipeDiameterFeet { get; set; }

        public long DuctSystemTypeId { get; set; } = -1;
        public long DuctTypeId { get; set; } = -1;
        public double DuctDiameterFeet { get; set; }
        public double DuctWidthFeet { get; set; }
        public double DuctHeightFeet { get; set; }

        public bool AutoConnectFittings { get; set; } = true;
    }

    /// <summary>
    /// Thread-safe snapshot of MEP systems, pipe/duct types, and nominal sizes in a document.
    /// Contains no live Revit API references, so the modeless WPF window can bind to it safely.
    /// </summary>
    public sealed class MepCatalogSnapshot
    {
        public List<MepSystemItem> PipingSystems { get; } = new List<MepSystemItem>();
        public List<MepTypeItem> PipeTypes { get; } = new List<MepTypeItem>();
        public Dictionary<long, List<double>> PipeSizesByTypeFeet { get; } = new Dictionary<long, List<double>>();
        public List<double> DefaultPipeSizesFeet { get; } = new List<double>();

        public List<MepSystemItem> DuctSystems { get; } = new List<MepSystemItem>();
        public List<MepTypeItem> DuctTypes { get; } = new List<MepTypeItem>();
        public List<double> RoundDuctSizesFeet { get; } = new List<double>();
        public List<double> RectDuctSizesFeet { get; } = new List<double>();

        public IReadOnlyList<double> GetPipeSizesFeet(long pipeTypeId)
        {
            if (PipeSizesByTypeFeet.TryGetValue(pipeTypeId, out List<double> list) && list != null && list.Count > 0)
            {
                return list;
            }

            return DefaultPipeSizesFeet;
        }
    }

    /// <summary>Builds <see cref="MepCatalogSnapshot"/> instances from an active Revit document.</summary>
    public static class MepCatalog
    {
        private const double MmToFeet = 1.0 / 304.8;

        private static readonly double[] FallbackPipeMm =
        {
            15, 20, 25, 32, 40, 50, 65, 80, 100, 125, 150, 200, 250, 300
        };

        private static readonly double[] FallbackRoundDuctMm =
        {
            100, 125, 150, 160, 200, 250, 315, 355, 400, 450, 500, 630, 800
        };

        private static readonly double[] FallbackRectDuctMm =
        {
            150, 200, 250, 300, 350, 400, 450, 500, 600, 700, 800, 1000, 1200
        };

        public static MepCatalogSnapshot Build(Document document)
        {
            MepCatalogSnapshot snapshot = new MepCatalogSnapshot();

            if (document == null || !document.IsValidObject)
            {
                PopulateFallbacks(snapshot);
                return snapshot;
            }

            CollectPiping(document, snapshot);
            CollectDucting(document, snapshot);
            PopulateFallbacks(snapshot);

            return snapshot;
        }

        private static void CollectPiping(Document document, MepCatalogSnapshot snapshot)
        {
            try
            {
                List<PipingSystemType> systems = new FilteredElementCollector(document)
                    .OfClass(typeof(PipingSystemType))
                    .Cast<PipingSystemType>()
                    .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();

                foreach (PipingSystemType system in systems)
                {
                    snapshot.PipingSystems.Add(new MepSystemItem
                    {
                        Id = system.Id.Value,
                        Name = system.Name
                    });
                }
            }
            catch
            {
                // Keep going if piping classes are unavailable.
            }

            HashSet<double> allDocPipeSizes = new HashSet<double>();
            try
            {
                IEnumerable<Segment> segments = new FilteredElementCollector(document)
                    .OfClass(typeof(Segment))
                    .Cast<Segment>();

                foreach (Segment seg in segments)
                {
                    AddSegmentSizes(seg, allDocPipeSizes);
                }
            }
            catch
            {
                // Ignore and rely on per-type or fallback sizes.
            }

            try
            {
                List<PipeType> types = new FilteredElementCollector(document)
                    .OfClass(typeof(PipeType))
                    .Cast<PipeType>()
                    .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();

                foreach (PipeType pipeType in types)
                {
                    long typeId = pipeType.Id.Value;
                    snapshot.PipeTypes.Add(new MepTypeItem
                    {
                        Id = typeId,
                        Name = pipeType.Name,
                        Profile = DuctProfileKind.Round
                    });

                    HashSet<double> typeSizes = new HashSet<double>();
                    try
                    {
                        RoutingPreferenceManager rpm = pipeType.RoutingPreferenceManager;
                        if (rpm != null)
                        {
                            int count = rpm.GetNumberOfRules(RoutingPreferenceRuleGroupType.Segments);
                            for (int i = 0; i < count; i++)
                            {
                                RoutingPreferenceRule rule = rpm.GetRule(RoutingPreferenceRuleGroupType.Segments, i);
                                if (rule != null && rule.MEPPartId != ElementId.InvalidElementId)
                                {
                                    Segment seg = document.GetElement(rule.MEPPartId) as Segment;
                                    AddRuleSegmentSizes(rule, seg, typeSizes);
                                }
                            }
                        }
                    }
                    catch
                    {
                        // RoutingPreferenceManager can fail on incomplete pipe types.
                    }

                    if (typeSizes.Count > 0)
                    {
                        snapshot.PipeSizesByTypeFeet[typeId] = SortDistinctSizes(typeSizes);
                        foreach (double d in typeSizes)
                        {
                            allDocPipeSizes.Add(d);
                        }
                    }
                }
            }
            catch
            {
                // Keep going if pipe types cannot be read.
            }

            if (allDocPipeSizes.Count > 0)
            {
                snapshot.DefaultPipeSizesFeet.AddRange(SortDistinctSizes(allDocPipeSizes));
            }
        }

        private static void AddRuleSegmentSizes(RoutingPreferenceRule rule, Segment segment, HashSet<double> target)
        {
            if (segment == null)
            {
                return;
            }

            double minSize = 0.0;
            double maxSize = double.MaxValue;
            try
            {
                if (rule != null && rule.NumberOfCriteria > 0)
                {
                    PrimarySizeCriterion psc = rule.GetCriterion(0) as PrimarySizeCriterion;
                    if (psc != null)
                    {
                        minSize = psc.MinimumSize - 1e-5;
                        maxSize = psc.MaximumSize + 1e-5;
                    }
                }
            }
            catch
            {
                minSize = 0.0;
                maxSize = double.MaxValue;
            }

            try
            {
                ICollection<MEPSize> sizes = segment.GetSizes();
                if (sizes == null)
                {
                    return;
                }

                foreach (MEPSize size in sizes)
                {
                    if (size != null && size.NominalDiameter > 1e-6 &&
                        size.NominalDiameter >= minSize && size.NominalDiameter <= maxSize)
                    {
                        target.Add(Math.Round(size.NominalDiameter, 6));
                    }
                }
            }
            catch
            {
                // Ignore malformed size entries.
            }
        }

        private static void AddSegmentSizes(Segment segment, HashSet<double> target)
        {
            if (segment == null)
            {
                return;
            }

            try
            {
                ICollection<MEPSize> sizes = segment.GetSizes();
                if (sizes == null)
                {
                    return;
                }

                foreach (MEPSize size in sizes)
                {
                    if (size != null && size.NominalDiameter > 1e-6)
                    {
                        target.Add(Math.Round(size.NominalDiameter, 6));
                    }
                }
            }
            catch
            {
                // Ignore malformed size entries.
            }
        }

        private static void CollectDucting(Document document, MepCatalogSnapshot snapshot)
        {
            try
            {
                List<MechanicalSystemType> systems = new FilteredElementCollector(document)
                    .OfClass(typeof(MechanicalSystemType))
                    .Cast<MechanicalSystemType>()
                    .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();

                foreach (MechanicalSystemType system in systems)
                {
                    snapshot.DuctSystems.Add(new MepSystemItem
                    {
                        Id = system.Id.Value,
                        Name = system.Name
                    });
                }
            }
            catch
            {
                // Keep going if mechanical systems are unavailable.
            }

            try
            {
                List<DuctType> types = new FilteredElementCollector(document)
                    .OfClass(typeof(DuctType))
                    .Cast<DuctType>()
                    .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();

                foreach (DuctType ductType in types)
                {
                    snapshot.DuctTypes.Add(new MepTypeItem
                    {
                        Id = ductType.Id.Value,
                        Name = ductType.Name,
                        Profile = ResolveDuctProfile(ductType)
                    });
                }
            }
            catch
            {
                // Keep going if duct types cannot be read.
            }

            try
            {
                DuctSizeSettings sizeSettings = DuctSizeSettings.GetDuctSizeSettings(document);
                if (sizeSettings != null)
                {
                    HashSet<double> roundSizes = new HashSet<double>();
                    HashSet<double> roundAllSizes = new HashSet<double>();
                    HashSet<double> rectSizes = new HashSet<double>();
                    HashSet<double> rectAllSizes = new HashSet<double>();

                    foreach (KeyValuePair<DuctShape, DuctSizes> pair in sizeSettings)
                    {
                        if (pair.Value == null)
                        {
                            continue;
                        }

                        foreach (MEPSize size in pair.Value)
                        {
                            if (size == null || size.NominalDiameter <= 1e-6)
                            {
                                continue;
                            }

                            double rounded = Math.Round(size.NominalDiameter, 6);
                            if (pair.Key == DuctShape.Round)
                            {
                                roundAllSizes.Add(rounded);
                                if (size.UsedInSizeLists)
                                {
                                    roundSizes.Add(rounded);
                                }
                            }
                            else
                            {
                                rectAllSizes.Add(rounded);
                                if (size.UsedInSizeLists)
                                {
                                    rectSizes.Add(rounded);
                                }
                            }
                        }
                    }

                    HashSet<double> chosenRound = roundSizes.Count > 0 ? roundSizes : roundAllSizes;
                    if (chosenRound.Count > 0)
                    {
                        snapshot.RoundDuctSizesFeet.AddRange(SortDistinctSizes(chosenRound));
                    }

                    HashSet<double> chosenRect = rectSizes.Count > 0 ? rectSizes : rectAllSizes;
                    if (chosenRect.Count > 0)
                    {
                        snapshot.RectDuctSizesFeet.AddRange(SortDistinctSizes(chosenRect));
                    }
                }
            }
            catch
            {
                // Fall back to standard duct dimensions below.
            }
        }

        public static DuctProfileKind ResolveDuctProfile(DuctType ductType)
        {
            if (ductType == null)
            {
                return DuctProfileKind.Rectangular;
            }

            try
            {
                ConnectorProfileType shape = ductType.Shape;
                if (shape == ConnectorProfileType.Round)
                {
                    return DuctProfileKind.Round;
                }

                if (shape == ConnectorProfileType.Oval)
                {
                    return DuctProfileKind.Oval;
                }

                if (shape == ConnectorProfileType.Rectangular)
                {
                    return DuctProfileKind.Rectangular;
                }
            }
            catch
            {
                // Fall back to family/name heuristics if Shape is unavailable.
            }

            string family = (ductType.FamilyName ?? string.Empty) + " " + (ductType.Name ?? string.Empty);
            if (family.IndexOf("round", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return DuctProfileKind.Round;
            }

            if (family.IndexOf("oval", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return DuctProfileKind.Oval;
            }

            return DuctProfileKind.Rectangular;
        }

        private static void PopulateFallbacks(MepCatalogSnapshot snapshot)
        {
            if (snapshot.DefaultPipeSizesFeet.Count == 0)
            {
                foreach (double mm in FallbackPipeMm)
                {
                    snapshot.DefaultPipeSizesFeet.Add(mm * MmToFeet);
                }
            }

            if (snapshot.RoundDuctSizesFeet.Count == 0)
            {
                foreach (double mm in FallbackRoundDuctMm)
                {
                    snapshot.RoundDuctSizesFeet.Add(mm * MmToFeet);
                }
            }

            if (snapshot.RectDuctSizesFeet.Count == 0)
            {
                foreach (double mm in FallbackRectDuctMm)
                {
                    snapshot.RectDuctSizesFeet.Add(mm * MmToFeet);
                }
            }
        }

        private static List<double> SortDistinctSizes(IEnumerable<double> values)
        {
            List<double> sorted = values.OrderBy(v => v).ToList();
            List<double> deduplicated = new List<double>(sorted.Count);
            foreach (double value in sorted)
            {
                if (deduplicated.Count == 0 || Math.Abs(deduplicated[deduplicated.Count - 1] - value) > 1e-4)
                {
                    deduplicated.Add(value);
                }
            }

            return deduplicated;
        }
    }
}
