using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;

namespace PlantDraw.Core
{
    public sealed class SegmentResult
    {
        public ElementId ElementId { get; set; } = ElementId.InvalidElementId;
        public ElementId SketchPlaneId { get; set; } = ElementId.InvalidElementId;
        public List<ElementId> FittingIds { get; } = new List<ElementId>();
        public ElementId TrimmedPreviousElementId { get; set; } = ElementId.InvalidElementId;
        public XYZ StartPoint { get; set; } = XYZ.Zero;
        public XYZ EndPoint { get; set; } = XYZ.Zero;
        public double Length { get; set; }
        public string Kind { get; set; }
        public string FittingNote { get; set; }
        public string FittingWarning { get; set; }
    }

    /// <summary>Creates the geometry (and optional auto-fittings) for one committed segment.</summary>
    public static class SegmentFactory
    {
        /// <summary>Minimum length for model lines (~0.3 mm).</summary>
        public const double MinimumLength = 1e-3;

        /// <summary>Revit MEP curves refuse lengths shorter than 1/10 inch (~2.54 mm).</summary>
        public const double MinimumMepLength = 0.01;

        /// <summary>
        /// Commits a segment and (when applicable) auto-connects it to the active chain / snapped connector
        /// inside a single assimilated <see cref="TransactionGroup"/>.
        /// </summary>
        public static SegmentResult CommitSegment(
            Document document,
            XYZ start,
            XYZ end,
            SegmentKind kind,
            PlaneMode planeMode,
            IDictionary<string, ElementId> planeCache,
            bool pinViewWorkPlane,
            View view,
            MepSegmentOptions mepOptions,
            ElementId previousElementId,
            bool previousIsBranch)
        {
            if (document == null)
            {
                throw new InvalidOperationException("No document is available.");
            }

            SegmentResult result = null;

            using (TransactionGroup group = new TransactionGroup(document, "Plant Draw - segment"))
            {
                group.Start();
                try
                {
                    Tx.Run(document, "Plant Draw - create segment", () =>
                    {
                        result = Create(
                            document,
                            start,
                            end,
                            kind,
                            planeMode,
                            planeCache,
                            pinViewWorkPlane,
                            view,
                            mepOptions);
                    }, silentRollbackOnError: false);

                    bool shouldAutoFit = result != null &&
                                         result.ElementId != ElementId.InvalidElementId &&
                                         (kind == SegmentKind.Pipe || kind == SegmentKind.Duct) &&
                                         (mepOptions == null || mepOptions.AutoConnectFittings) &&
                                         previousElementId != null &&
                                         previousElementId != ElementId.InvalidElementId;

                    if (shouldAutoFit)
                    {
                        try
                        {
                            Tx.Run(document, "Plant Draw - connect fitting", () =>
                            {
                                MEPCurve createdCurve = document.GetElement(result.ElementId) as MEPCurve;
                                MepConnectorHelper.ConnectToPrevious(
                                    document,
                                    previousElementId,
                                    previousIsBranch,
                                    createdCurve,
                                    start,
                                    end,
                                    out List<ElementId> fittingIds,
                                    out ElementId trimmedPrevId,
                                    out string fittingNote);

                                if (fittingIds != null && fittingIds.Count > 0)
                                {
                                    result.FittingIds.AddRange(fittingIds);
                                }

                                result.TrimmedPreviousElementId = trimmedPrevId;
                                result.FittingNote = fittingNote;
                            }, silentRollbackOnError: true);
                        }
                        catch (Exception fitError)
                        {
                            result.FittingWarning = fitError.Message;
                        }
                    }

                    group.Assimilate();
                }
                catch
                {
                    try
                    {
                        if (group.HasStarted())
                        {
                            group.RollBack();
                        }
                    }
                    catch
                    {
                        // Group already closed.
                    }

                    throw;
                }
            }

            return result;
        }

        public static SegmentResult Create(
            Document document,
            XYZ start,
            XYZ end,
            SegmentKind kind,
            PlaneMode planeMode,
            IDictionary<string, ElementId> planeCache,
            bool pinViewWorkPlane,
            View view,
            MepSegmentOptions mepOptions = null)
        {
            double length = Vec.Distance(start, end);
            double minRequired = (kind == SegmentKind.Pipe || kind == SegmentKind.Duct)
                ? MinimumMepLength
                : MinimumLength;

            if (length < minRequired)
            {
                throw new InvalidOperationException("The segment is too short to build. Increase the distance.");
            }

            switch (kind)
            {
                case SegmentKind.Pipe:
                    return CreatePipe(document, start, end, length, mepOptions);
                case SegmentKind.Duct:
                    return CreateDuct(document, start, end, length, mepOptions);
                default:
                    return CreateModelLine(document, start, end, length, planeMode, planeCache, pinViewWorkPlane, view);
            }
        }

        private static SegmentResult CreateModelLine(
            Document document,
            XYZ start,
            XYZ end,
            double length,
            PlaneMode planeMode,
            IDictionary<string, ElementId> planeCache,
            bool pinViewWorkPlane,
            View view)
        {
            XYZ direction = Vec.Unit(Vec.Sub(end, start));

            bool created;
            SketchPlane sketchPlane = WorkPlaneFactory.Resolve(document, start, direction, planeMode, planeCache, out created);

            if (pinViewWorkPlane && view != null && view.IsValidObject)
            {
                try
                {
                    view.SketchPlane = sketchPlane;
                }
                catch
                {
                    // Not every view accepts a work plane; the curve itself is what matters.
                }
            }

            Line line = Line.CreateBound(start, end);
            ModelCurve curve = document.Create.NewModelCurve(line, sketchPlane);

            return new SegmentResult
            {
                ElementId = curve.Id,
                SketchPlaneId = created ? sketchPlane.Id : ElementId.InvalidElementId,
                StartPoint = start,
                EndPoint = end,
                Length = length,
                Kind = "model line"
            };
        }

        private static SegmentResult CreatePipe(
            Document document,
            XYZ start,
            XYZ end,
            double length,
            MepSegmentOptions options)
        {
            PipeType pipeType = ResolvePipeType(document, options == null ? -1 : options.PipeTypeId);
            if (pipeType == null)
            {
                throw new InvalidOperationException(
                    "This project has no pipe type. Load a piping template/family or switch Draw as to Model line.");
            }

            PipingSystemType systemType = ResolvePipingSystemType(document, options == null ? -1 : options.PipeSystemTypeId);
            if (systemType == null)
            {
                throw new InvalidOperationException(
                    "This project has no piping system type. Add one under Manage > MEP Settings (or switch to Model line).");
            }

            Level level = FindLevel(document, start);
            if (level == null)
            {
                throw new InvalidOperationException("This project has no levels, so a pipe cannot be placed.");
            }

            // Revit API order: (document, systemTypeId, pipeTypeId, levelId, startPoint, endPoint)
            Pipe pipe = Pipe.Create(document, systemType.Id, pipeType.Id, level.Id, start, end);

            if (options != null && options.PipeDiameterFeet > 1e-5)
            {
                ApplyPipeSegmentAndDiameter(document, pipe, pipeType, options.PipeDiameterFeet);
            }

            return new SegmentResult
            {
                ElementId = pipe.Id,
                SketchPlaneId = ElementId.InvalidElementId,
                StartPoint = start,
                EndPoint = end,
                Length = length,
                Kind = "pipe"
            };
        }

        /// <summary>
        /// Ensures multi-rule PipeTypes (e.g. Copper for small sizes and Carbon Steel for large sizes)
        /// switch to the matching PipeSegment rule before applying the nominal diameter.
        /// </summary>
        private static void ApplyPipeSegmentAndDiameter(Document document, Pipe pipe, PipeType pipeType, double targetDiameterFeet)
        {
            double resolvedDiameter = targetDiameterFeet;
            ElementId matchedSegmentId = ElementId.InvalidElementId;

            try
            {
                RoutingPreferenceManager rpm = pipeType == null ? null : pipeType.RoutingPreferenceManager;
                if (rpm != null)
                {
                    int ruleCount = rpm.GetNumberOfRules(RoutingPreferenceRuleGroupType.Segments);
                    ElementId fallbackSegId = ElementId.InvalidElementId;
                    double fallbackDiff = double.MaxValue;
                    double fallbackNominal = targetDiameterFeet;

                    for (int i = 0; i < ruleCount; i++)
                    {
                        RoutingPreferenceRule rule = rpm.GetRule(RoutingPreferenceRuleGroupType.Segments, i);
                        if (rule == null || rule.MEPPartId == ElementId.InvalidElementId)
                        {
                            continue;
                        }

                        Segment seg = document.GetElement(rule.MEPPartId) as Segment;
                        if (seg == null)
                        {
                            continue;
                        }

                        bool inRange = true;
                        if (rule.NumberOfCriteria > 0 && rule.GetCriterion(0) is PrimarySizeCriterion psc)
                        {
                            inRange = targetDiameterFeet >= psc.MinimumSize - 1e-4 &&
                                      targetDiameterFeet <= psc.MaximumSize + 1e-4;
                        }

                        foreach (MEPSize size in seg.GetSizes())
                        {
                            if (size == null)
                            {
                                continue;
                            }

                            double diff = Math.Abs(size.NominalDiameter - targetDiameterFeet);
                            if (inRange && diff <= 1e-3)
                            {
                                matchedSegmentId = seg.Id;
                                resolvedDiameter = size.NominalDiameter;
                                break;
                            }

                            if (inRange && diff < fallbackDiff)
                            {
                                fallbackDiff = diff;
                                fallbackSegId = seg.Id;
                                fallbackNominal = size.NominalDiameter;
                            }
                        }

                        if (matchedSegmentId != ElementId.InvalidElementId)
                        {
                            break;
                        }
                    }

                    if (matchedSegmentId == ElementId.InvalidElementId && fallbackSegId != ElementId.InvalidElementId && fallbackDiff <= 0.02)
                    {
                        matchedSegmentId = fallbackSegId;
                        resolvedDiameter = fallbackNominal;
                    }
                }
            }
            catch
            {
                // Fall through and set diameter directly.
            }

            if (matchedSegmentId != ElementId.InvalidElementId)
            {
                try
                {
                    Parameter segParam = pipe.get_Parameter(BuiltInParameter.RBS_PIPE_SEGMENT_PARAM);
                    if (segParam != null && !segParam.IsReadOnly)
                    {
                        segParam.Set(matchedSegmentId);
                    }
                }
                catch
                {
                    // Ignore if pipe segment parameter cannot be reassigned.
                }
            }

            Parameter diamParam = pipe.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
            if (diamParam != null && !diamParam.IsReadOnly)
            {
                diamParam.Set(resolvedDiameter);
            }
        }

        private static SegmentResult CreateDuct(
            Document document,
            XYZ start,
            XYZ end,
            double length,
            MepSegmentOptions options)
        {
            DuctType ductType = ResolveDuctType(document, options == null ? -1 : options.DuctTypeId);
            if (ductType == null)
            {
                throw new InvalidOperationException(
                    "This project has no duct type. Load a mechanical template/family or switch Draw as to Model line.");
            }

            MechanicalSystemType systemType = ResolveDuctSystemType(document, options == null ? -1 : options.DuctSystemTypeId);
            if (systemType == null)
            {
                throw new InvalidOperationException(
                    "This project has no mechanical (HVAC) system type. Add one under Manage > MEP Settings (or switch to Model line).");
            }

            Level level = FindLevel(document, start);
            if (level == null)
            {
                throw new InvalidOperationException("This project has no levels, so a duct cannot be placed.");
            }

            // Revit API order: (document, systemTypeId, ductTypeId, levelId, startPoint, endPoint)
            Duct duct = Duct.Create(document, systemType.Id, ductType.Id, level.Id, start, end);

            DuctProfileKind profile = MepCatalog.ResolveDuctProfile(ductType);
            if (options != null)
            {
                if (profile == DuctProfileKind.Round)
                {
                    if (options.DuctDiameterFeet > 1e-5)
                    {
                        Parameter dParam = duct.get_Parameter(BuiltInParameter.RBS_CURVE_DIAMETER_PARAM);
                        if (dParam != null && !dParam.IsReadOnly)
                        {
                            dParam.Set(options.DuctDiameterFeet);
                        }
                    }
                }
                else
                {
                    if (options.DuctWidthFeet > 1e-5)
                    {
                        Parameter wParam = duct.get_Parameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM);
                        if (wParam != null && !wParam.IsReadOnly)
                        {
                            wParam.Set(options.DuctWidthFeet);
                        }
                    }

                    if (options.DuctHeightFeet > 1e-5)
                    {
                        Parameter hParam = duct.get_Parameter(BuiltInParameter.RBS_CURVE_HEIGHT_PARAM);
                        if (hParam != null && !hParam.IsReadOnly)
                        {
                            hParam.Set(options.DuctHeightFeet);
                        }
                    }
                }
            }

            return new SegmentResult
            {
                ElementId = duct.Id,
                SketchPlaneId = ElementId.InvalidElementId,
                StartPoint = start,
                EndPoint = end,
                Length = length,
                Kind = "duct"
            };
        }

        private static PipeType ResolvePipeType(Document document, long preferredId)
        {
            if (preferredId > 0)
            {
                PipeType match = document.GetElement(new ElementId(preferredId)) as PipeType;
                if (match != null && match.IsValidObject)
                {
                    return match;
                }
            }

            return new FilteredElementCollector(document)
                .OfClass(typeof(PipeType))
                .Cast<PipeType>()
                .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
                .FirstOrDefault();
        }

        private static PipingSystemType ResolvePipingSystemType(Document document, long preferredId)
        {
            if (preferredId > 0)
            {
                PipingSystemType match = document.GetElement(new ElementId(preferredId)) as PipingSystemType;
                if (match != null && match.IsValidObject)
                {
                    return match;
                }
            }

            return new FilteredElementCollector(document)
                .OfClass(typeof(PipingSystemType))
                .Cast<PipingSystemType>()
                .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
                .FirstOrDefault();
        }

        private static DuctType ResolveDuctType(Document document, long preferredId)
        {
            if (preferredId > 0)
            {
                DuctType match = document.GetElement(new ElementId(preferredId)) as DuctType;
                if (match != null && match.IsValidObject)
                {
                    return match;
                }
            }

            return new FilteredElementCollector(document)
                .OfClass(typeof(DuctType))
                .Cast<DuctType>()
                .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
                .FirstOrDefault();
        }

        private static MechanicalSystemType ResolveDuctSystemType(Document document, long preferredId)
        {
            if (preferredId > 0)
            {
                MechanicalSystemType match = document.GetElement(new ElementId(preferredId)) as MechanicalSystemType;
                if (match != null && match.IsValidObject)
                {
                    return match;
                }
            }

            return new FilteredElementCollector(document)
                .OfClass(typeof(MechanicalSystemType))
                .Cast<MechanicalSystemType>()
                .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
                .FirstOrDefault();
        }

        public static Level FindLevel(Document document, XYZ point)
        {
            List<Level> levels = new FilteredElementCollector(document)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(level => level.ProjectElevation)
                .ToList();

            if (levels.Count == 0)
            {
                return null;
            }

            Level best = levels[0];
            foreach (Level level in levels)
            {
                if (level.ProjectElevation <= point.Z + 1e-6)
                {
                    best = level;
                }
            }

            return best;
        }

        public static string DescribePoint(XYZ point, LengthDisplay display)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "E {0}  N {1}  Z {2}",
                LengthUnits.FormatNumber(point.X, display),
                LengthUnits.FormatNumber(point.Y, display),
                LengthUnits.FormatNumber(point.Z, display));
        }
    }
}
