using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI.Selection;

namespace PlantDraw.Core
{
    /// <summary>Details captured when snapping the anchor onto an existing MEP element or connector.</summary>
    public sealed class ConnectorSnapInfo
    {
        public XYZ Point { get; set; } = XYZ.Zero;
        public ElementId HostElementId { get; set; } = ElementId.InvalidElementId;
        public bool IsBranchOnCurve { get; set; }
        public SegmentKind SuggestedKind { get; set; } = SegmentKind.Pipe;
        public long SystemTypeId { get; set; } = -1;
        public long ElementTypeId { get; set; } = -1;
        public DuctProfileKind Profile { get; set; } = DuctProfileKind.Round;
        public double DiameterFeet { get; set; }
        public double WidthFeet { get; set; }
        public double HeightFeet { get; set; }
        public XYZ OutwardDirection { get; set; } = XYZ.Zero;
        public string Summary { get; set; } = string.Empty;
    }

    /// <summary>Selection filter that accepts pipes, ducts, fittings, accessories, and MEP equipment.</summary>
    public sealed class MepElementSelectionFilter : ISelectionFilter
    {
        public bool AllowElement(Element elem)
        {
            if (elem == null)
            {
                return false;
            }

            if (elem is Pipe || elem is Duct)
            {
                return true;
            }

            ConnectorSet connectors = MepConnectorHelper.GetConnectorSet(elem);
            if (connectors == null)
            {
                return false;
            }

            foreach (Connector connector in connectors)
            {
                if (MepConnectorHelper.IsRoutableConnector(connector))
                {
                    return true;
                }
            }

            return false;
        }

        public bool AllowReference(Reference reference, XYZ position)
        {
            return true;
        }
    }

    /// <summary>
    /// Connector discovery, snapping, cross-section alignment, and automatic fitting insertion
    /// (elbows, transitions, unions, tees, and takeoffs) for Pipe and Duct routing.
    /// </summary>
    public static class MepConnectorHelper
    {
        public static ConnectorSet GetConnectorSet(Element element)
        {
            if (element == null || !element.IsValidObject)
            {
                return null;
            }

            if (element is MEPCurve mepCurve)
            {
                return mepCurve.ConnectorManager == null ? null : mepCurve.ConnectorManager.Connectors;
            }

            if (element is FamilyInstance instance && instance.MEPModel != null && instance.MEPModel.ConnectorManager != null)
            {
                return instance.MEPModel.ConnectorManager.Connectors;
            }

            return null;
        }

        public static bool IsRoutableConnector(Connector connector)
        {
            if (connector == null || !connector.IsValidObject)
            {
                return false;
            }

            Domain domain = connector.Domain;
            if (domain != Domain.DomainPiping && domain != Domain.DomainHvac)
            {
                return false;
            }

            ConnectorType type = connector.ConnectorType;
            return type == ConnectorType.End ||
                   type == ConnectorType.Curve ||
                   type == ConnectorType.Physical;
        }

        /// <summary>
        /// Inspects a picked or selected Revit element and resolves either its nearest open connector
        /// or a centerline branch point (for tees/taps along an existing pipe or duct).
        /// </summary>
        public static bool TrySnapElement(
            Document document,
            Element element,
            XYZ pickPointHint,
            LengthDisplay displayUnits,
            out ConnectorSnapInfo info)
        {
            info = null;
            if (document == null || element == null || !element.IsValidObject)
            {
                return false;
            }

            ConnectorSet connectorSet = GetConnectorSet(element);
            if (connectorSet == null)
            {
                return false;
            }

            List<Connector> connectors = new List<Connector>();
            foreach (Connector c in connectorSet)
            {
                if (IsRoutableConnector(c))
                {
                    connectors.Add(c);
                }
            }

            if (connectors.Count == 0)
            {
                return false;
            }

            // Pipe or Duct: support both open-end continuation and mid-run branching (Tee / Tap).
            if (element is MEPCurve curveElement && (element is Pipe || element is Duct))
            {
                return TrySnapMepCurve(document, curveElement, connectors, pickPointHint, displayUnits, out info);
            }

            // Equipment, valve, fitting, terminal: prefer open connectors closest to the click hint.
            List<Connector> candidates = connectors.Where(c => !c.IsConnected).ToList();
            if (candidates.Count == 0)
            {
                candidates = connectors;
            }

            Connector chosen = ChooseClosestConnector(candidates, pickPointHint);
            if (chosen == null)
            {
                return false;
            }

            info = BuildSnapFromConnector(document, element, chosen, false, displayUnits);
            return info != null;
        }

        private static bool TrySnapMepCurve(
            Document document,
            MEPCurve curveElement,
            List<Connector> connectors,
            XYZ pickPointHint,
            LengthDisplay displayUnits,
            out ConnectorSnapInfo info)
        {
            info = null;

            List<Connector> openEnds = connectors.Where(c => !c.IsConnected).ToList();

            // No click point (e.g. "Start from selection"): prefer the last open end connector.
            if (pickPointHint == null)
            {
                Connector chosenEnd = openEnds.Count > 0 ? openEnds[openEnds.Count - 1] : connectors[connectors.Count - 1];
                info = BuildSnapFromConnector(document, curveElement, chosenEnd, false, displayUnits);
                return info != null;
            }

            // Project the 3D surface click onto the curve centerline first.
            XYZ centerlinePoint = pickPointHint;
            Curve locationCurve = (curveElement.Location as LocationCurve)?.Curve;
            if (locationCurve != null)
            {
                try
                {
                    IntersectionResult proj = locationCurve.Project(pickPointHint);
                    if (proj != null && proj.XYZPoint != null)
                    {
                        centerlinePoint = proj.XYZPoint;
                    }
                }
                catch
                {
                    centerlinePoint = pickPointHint;
                }
            }

            double characteristicSize = EstimateCharacteristicSizeFeet(connectors[0]);
            double endSnapThreshold = Math.Max(characteristicSize * 1.75, 0.5); // at least ~150 mm

            Connector nearestOpenEnd = ChooseClosestConnector(openEnds, centerlinePoint);
            if (nearestOpenEnd != null && Vec.Distance(nearestOpenEnd.Origin, centerlinePoint) <= endSnapThreshold)
            {
                info = BuildSnapFromConnector(document, curveElement, nearestOpenEnd, false, displayUnits);
                return info != null;
            }

            // Check if the click is along the interior of the pipe/duct -> Branch (Tee / Takeoff).
            if (locationCurve != null)
            {
                XYZ p0 = locationCurve.GetEndPoint(0);
                XYZ p1 = locationCurve.GetEndPoint(1);
                double margin = Math.Max(characteristicSize * 0.75, 0.2);
                if (Vec.Distance(centerlinePoint, p0) > margin && Vec.Distance(centerlinePoint, p1) > margin)
                {
                    Connector refConnector = connectors[0];
                    info = BuildSnapFromConnector(document, curveElement, refConnector, true, displayUnits);
                    if (info != null)
                    {
                        info.Point = centerlinePoint;
                        info.OutwardDirection = XYZ.Zero;
                    }

                    return info != null;
                }
            }

            Connector fallback = nearestOpenEnd ?? ChooseClosestConnector(connectors, centerlinePoint);
            if (fallback == null)
            {
                return false;
            }

            info = BuildSnapFromConnector(document, curveElement, fallback, false, displayUnits);
            return info != null;
        }

        /// <summary>
        /// Checks whether a free 3D point picked with <c>PickPoint</c> landed right on an open MEP connector.
        /// </summary>
        public static bool TryFindOpenConnectorAtPoint(
            Document document,
            XYZ point,
            double toleranceFeet,
            LengthDisplay displayUnits,
            out ConnectorSnapInfo info)
        {
            info = null;
            if (document == null || !document.IsValidObject || point == null)
            {
                return false;
            }

            try
            {
                XYZ min = new XYZ(point.X - toleranceFeet, point.Y - toleranceFeet, point.Z - toleranceFeet);
                XYZ max = new XYZ(point.X + toleranceFeet, point.Y + toleranceFeet, point.Z + toleranceFeet);
                Outline outline = new Outline(min, max);
                BoundingBoxIntersectsFilter bbFilter = new BoundingBoxIntersectsFilter(outline);

                IList<Element> nearby = new FilteredElementCollector(document)
                    .WherePasses(bbFilter)
                    .WhereElementIsNotElementType()
                    .ToElements();

                Connector bestConnector = null;
                Element bestOwner = null;
                double bestDistance = toleranceFeet;

                foreach (Element element in nearby)
                {
                    ConnectorSet set = GetConnectorSet(element);
                    if (set == null)
                    {
                        continue;
                    }

                    foreach (Connector c in set)
                    {
                        if (!IsRoutableConnector(c) || c.IsConnected)
                        {
                            continue;
                        }

                        double d = Vec.Distance(c.Origin, point);
                        if (d <= bestDistance)
                        {
                            bestDistance = d;
                            bestConnector = c;
                            bestOwner = element;
                        }
                    }
                }

                if (bestConnector != null && bestOwner != null)
                {
                    info = BuildSnapFromConnector(document, bestOwner, bestConnector, false, displayUnits);
                    return info != null;
                }
            }
            catch
            {
                // Ignore spatial lookup issues and keep the raw point.
            }

            return false;
        }

        private static ConnectorSnapInfo BuildSnapFromConnector(
            Document document,
            Element owner,
            Connector connector,
            bool isBranch,
            LengthDisplay displayUnits)
        {
            SegmentKind kind = connector.Domain == Domain.DomainHvac ? SegmentKind.Duct : SegmentKind.Pipe;
            DuctProfileKind profile = DuctProfileKind.Round;
            double diameter = 0.0;
            double width = 0.0;
            double height = 0.0;

            try
            {
                ConnectorProfileType shape = connector.Shape;
                if (shape == ConnectorProfileType.Round)
                {
                    profile = DuctProfileKind.Round;
                    diameter = connector.Radius * 2.0;
                }
                else if (shape == ConnectorProfileType.Oval)
                {
                    profile = DuctProfileKind.Oval;
                    width = connector.Width;
                    height = connector.Height;
                }
                else
                {
                    profile = DuctProfileKind.Rectangular;
                    width = connector.Width;
                    height = connector.Height;
                }
            }
            catch
            {
                if (owner is Pipe pipe)
                {
                    Parameter p = pipe.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                    if (p != null)
                    {
                        diameter = p.AsDouble();
                    }
                }
            }

            long systemTypeId = ResolveSystemTypeId(document, owner, connector, kind);
            long elementTypeId = ResolveElementTypeId(owner, kind);

            XYZ outward = XYZ.Zero;
            try
            {
                if (connector.CoordinateSystem != null)
                {
                    outward = Vec.Unit(connector.CoordinateSystem.BasisZ);
                }
            }
            catch
            {
                outward = XYZ.Zero;
            }

            string sizeText = profile == DuctProfileKind.Round
                ? "dia " + LengthUnits.Format(diameter, displayUnits)
                : LengthUnits.FormatNumber(width, displayUnits) + "x" + LengthUnits.Format(height, displayUnits);

            string kindText = kind == SegmentKind.Duct ? "Duct" : "Pipe";
            string modeText = isBranch
                ? "branch centerline"
                : (connector.IsConnected ? "connector" : "open connector");

            return new ConnectorSnapInfo
            {
                Point = connector.Origin,
                HostElementId = owner.Id,
                IsBranchOnCurve = isBranch,
                SuggestedKind = kind,
                SystemTypeId = systemTypeId,
                ElementTypeId = elementTypeId,
                Profile = profile,
                DiameterFeet = diameter,
                WidthFeet = width,
                HeightFeet = height,
                OutwardDirection = outward,
                Summary = string.Format(CultureInfo.InvariantCulture, "{0} {1} ({2})", kindText, modeText, sizeText)
            };
        }

        private static long ResolveSystemTypeId(Document document, Element owner, Connector connector, SegmentKind kind)
        {
            try
            {
                if (connector.MEPSystem != null)
                {
                    ElementId sysId = connector.MEPSystem.GetTypeId();
                    if (sysId != null && sysId != ElementId.InvalidElementId)
                    {
                        return sysId.Value;
                    }
                }
            }
            catch
            {
                // Fall through to parameter / classification lookup.
            }

            if (owner is Pipe)
            {
                Parameter p = owner.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM);
                if (p != null && p.AsElementId() != ElementId.InvalidElementId)
                {
                    return p.AsElementId().Value;
                }
            }
            else if (owner is Duct)
            {
                Parameter p = owner.get_Parameter(BuiltInParameter.RBS_DUCT_SYSTEM_TYPE_PARAM);
                if (p != null && p.AsElementId() != ElementId.InvalidElementId)
                {
                    return p.AsElementId().Value;
                }
            }

            // Match equipment connector classification to a document system type,
            // preserving the user's currently chosen system type when it already matches that classification
            // (important in company templates with multiple SupplyAir / Hydronic system types).
            try
            {
                AppSettings currentSettings = PlantDrawRuntime.Settings;
                if (kind == SegmentKind.Pipe)
                {
                    string targetClass = connector.PipeSystemType.ToString();
                    List<PipingSystemType> matches = new FilteredElementCollector(document)
                        .OfClass(typeof(PipingSystemType))
                        .Cast<PipingSystemType>()
                        .Where(st => string.Equals(st.SystemClassification.ToString(), targetClass, StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    if (matches.Count > 0)
                    {
                        long preferredId = currentSettings == null ? -1 : currentSettings.PipeSystemTypeId;
                        PipingSystemType kept = matches.FirstOrDefault(st => st.Id.Value == preferredId);
                        if (kept != null)
                        {
                            return kept.Id.Value;
                        }

                        return matches[0].Id.Value;
                    }
                }
                else if (kind == SegmentKind.Duct)
                {
                    string targetClass = connector.DuctSystemType.ToString();
                    List<MechanicalSystemType> matches = new FilteredElementCollector(document)
                        .OfClass(typeof(MechanicalSystemType))
                        .Cast<MechanicalSystemType>()
                        .Where(st => string.Equals(st.SystemClassification.ToString(), targetClass, StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    if (matches.Count > 0)
                    {
                        long preferredId = currentSettings == null ? -1 : currentSettings.DuctSystemTypeId;
                        MechanicalSystemType kept = matches.FirstOrDefault(st => st.Id.Value == preferredId);
                        if (kept != null)
                        {
                            return kept.Id.Value;
                        }

                        // Prefer standard Supply / Return / Exhaust names before Outdoor/Fresh Air variants.
                        string keyword = targetClass.IndexOf("Supply", StringComparison.OrdinalIgnoreCase) >= 0
                            ? "Supply"
                            : targetClass.IndexOf("Return", StringComparison.OrdinalIgnoreCase) >= 0
                                ? "Return"
                                : targetClass.IndexOf("Exhaust", StringComparison.OrdinalIgnoreCase) >= 0
                                    ? "Exhaust"
                                    : string.Empty;

                        MechanicalSystemType named = string.IsNullOrEmpty(keyword)
                            ? null
                            : matches.FirstOrDefault(st => (st.Name ?? string.Empty).IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0);

                        return (named ?? matches[0]).Id.Value;
                    }
                }
            }
            catch
            {
                // Use current UI selection if classification lookup is unavailable.
            }

            return -1;
        }

        private static long ResolveElementTypeId(Element owner, SegmentKind kind)
        {
            if (kind == SegmentKind.Pipe && owner is Pipe)
            {
                ElementId typeId = owner.GetTypeId();
                return typeId != null && typeId != ElementId.InvalidElementId ? typeId.Value : -1;
            }

            if (kind == SegmentKind.Duct && owner is Duct)
            {
                ElementId typeId = owner.GetTypeId();
                return typeId != null && typeId != ElementId.InvalidElementId ? typeId.Value : -1;
            }

            return -1;
        }

        private static double EstimateCharacteristicSizeFeet(Connector connector)
        {
            if (connector == null)
            {
                return 0.33;
            }

            try
            {
                if (connector.Shape == ConnectorProfileType.Round)
                {
                    return Math.Max(0.1, connector.Radius * 2.0);
                }

                return Math.Max(0.1, Math.Max(connector.Width, connector.Height));
            }
            catch
            {
                return 0.33;
            }
        }

        public static Connector ChooseClosestConnector(IEnumerable<Connector> connectors, XYZ target)
        {
            Connector best = null;
            double bestDistance = double.MaxValue;

            foreach (Connector c in connectors)
            {
                if (c == null || !c.IsValidObject)
                {
                    continue;
                }

                if (target == null)
                {
                    return c;
                }

                double d = Vec.Distance(c.Origin, target);
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = c;
                }
            }

            return best;
        }

        public static Connector FindConnectorNear(Element element, XYZ point, double maxDistanceFeet, bool requireUnconnected)
        {
            ConnectorSet set = GetConnectorSet(element);
            if (set == null)
            {
                return null;
            }

            Connector best = null;
            double bestDistance = maxDistanceFeet;

            foreach (Connector c in set)
            {
                if (!IsRoutableConnector(c))
                {
                    continue;
                }

                if (requireUnconnected && c.IsConnected)
                {
                    continue;
                }

                double d = Vec.Distance(c.Origin, point);
                if (d <= bestDistance)
                {
                    bestDistance = d;
                    best = c;
                }
            }

            return best;
        }

        /// <summary>
        /// Automatically connects <paramref name="newCurve"/> at <paramref name="start"/> to
        /// <paramref name="previousElementId"/> with an elbow, union, transition, tee, or takeoff.
        /// Must be called inside an active Revit <see cref="Transaction"/>.
        /// </summary>
        public static void ConnectToPrevious(
            Document document,
            ElementId previousElementId,
            bool isBranchOnCurve,
            MEPCurve newCurve,
            XYZ start,
            XYZ end,
            out List<ElementId> createdFittingIds,
            out ElementId trimmedPreviousCurveId,
            out string fittingNote)
        {
            createdFittingIds = new List<ElementId>();
            trimmedPreviousCurveId = ElementId.InvalidElementId;
            fittingNote = null;

            if (document == null || newCurve == null || !newCurve.IsValidObject ||
                previousElementId == null || previousElementId == ElementId.InvalidElementId ||
                previousElementId == newCurve.Id)
            {
                return;
            }

            Element previous = document.GetElement(previousElementId);
            if (previous == null || !previous.IsValidObject)
            {
                return;
            }

            document.Regenerate();

            Connector cNewStart = FindConnectorNear(newCurve, start, 2.0, true);
            if (cNewStart == null)
            {
                return;
            }

            // Domain check: do not attempt to connect a Pipe to a Duct.
            Connector samplePrev = ChooseClosestConnector(CastConnectors(GetConnectorSet(previous)), start);
            if (samplePrev == null || samplePrev.Domain != cNewStart.Domain)
            {
                return;
            }

            if (isBranchOnCurve && previous is MEPCurve hostCurve)
            {
                ConnectBranch(document, hostCurve, newCurve, cNewStart, start, createdFittingIds, out fittingNote);
                return;
            }

            double searchRadius = Math.Max(EstimateCharacteristicSizeFeet(cNewStart) * 3.0, 1.5);
            Connector cPrev = FindConnectorNear(previous, start, searchRadius, true);
            if (cPrev == null)
            {
                return;
            }

            XYZ newDir = Vec.Unit(Vec.Sub(end, start));
            XYZ prevOutDir = XYZ.Zero;
            try
            {
                prevOutDir = Vec.Unit(cPrev.CoordinateSystem.BasisZ);
            }
            catch
            {
                prevOutDir = XYZ.Zero;
            }

            double dot = Vec.IsZero(prevOutDir) ? 0.0 : Vec.Dot(prevOutDir, newDir);

            // 180-degree reversal back into the previous segment cannot form a valid elbow.
            if (dot < -0.995)
            {
                fittingNote = "elbow skipped (180 deg reversal)";
                return;
            }

            // Collinear continuation (~0 deg): direct connect, union, or reducer/transition.
            if (dot > 0.998)
            {
                ConnectCollinear(document, previous, cPrev, cNewStart, createdFittingIds, out fittingNote);
                return;
            }

            // Angled turn (e.g. 45 or 90 deg): align rectangular riser cross-section if needed, then place elbow.
            if (newCurve is Duct newDuct && cNewStart.Shape != ConnectorProfileType.Round && Math.Abs(newDir.Z) > 0.99)
            {
                AlignVerticalDuctCrossSection(document, cPrev, newDuct, cNewStart, start, end);
                cNewStart = FindConnectorNear(newCurve, start, 2.0, true) ?? cNewStart;
            }

            try
            {
                FamilyInstance elbow = document.Create.NewElbowFitting(cPrev, cNewStart);
                if (elbow != null)
                {
                    createdFittingIds.Add(elbow.Id);
                    if (previous is MEPCurve)
                    {
                        trimmedPreviousCurveId = previous.Id;
                    }

                    fittingNote = "elbow inserted";
                }
            }
            catch (Exception firstError)
            {
                // When breaking out horizontally from a vertical rectangular duct whose W != H,
                // try matching the riser's perpendicular cross-section before giving up.
                if (previous is Duct && newCurve is Duct horizontalDuct &&
                    cNewStart.Shape != ConnectorProfileType.Round && Math.Abs(newDir.Z) < 1e-3 &&
                    TrySwapRectDuctAndInsertElbow(document, cPrev, horizontalDuct, start, out ElementId swappedElbowId))
                {
                    createdFittingIds.Add(swappedElbowId);
                    trimmedPreviousCurveId = previous.Id;
                    fittingNote = "elbow inserted (matched riser orientation)";
                    return;
                }

                throw new InvalidOperationException("Could not insert elbow (" + firstError.Message + ").", firstError);
            }
        }

        private static void ConnectCollinear(
            Document document,
            Element previous,
            Connector cPrev,
            Connector cNewStart,
            List<ElementId> createdFittingIds,
            out string fittingNote)
        {
            fittingNote = null;
            bool sameSize = AreSameSize(cPrev, cNewStart);

            if (!sameSize)
            {
                try
                {
                    FamilyInstance transition = document.Create.NewTransitionFitting(cPrev, cNewStart);
                    if (transition != null)
                    {
                        createdFittingIds.Add(transition.Id);
                        fittingNote = "transition inserted";
                        return;
                    }
                }
                catch
                {
                    // Fall through to direct connector hook-up if no transition family is configured.
                }
            }

            if (previous is FamilyInstance)
            {
                cNewStart.ConnectTo(cPrev);
                fittingNote = "connected to equipment/fitting";
                return;
            }

            try
            {
                FamilyInstance union = document.Create.NewUnionFitting(cPrev, cNewStart);
                if (union != null)
                {
                    createdFittingIds.Add(union.Id);
                    fittingNote = "union inserted";
                    return;
                }
            }
            catch
            {
                cNewStart.ConnectTo(cPrev);
                fittingNote = "connected";
            }
        }

        private static void ConnectBranch(
            Document document,
            MEPCurve hostCurve,
            MEPCurve branchCurve,
            Connector cBranchStart,
            XYZ branchPoint,
            List<ElementId> createdFittingIds,
            out string fittingNote)
        {
            fittingNote = null;

            JunctionType preferred = JunctionType.Tee;
            try
            {
                MEPCurveType curveType = document.GetElement(hostCurve.GetTypeId()) as MEPCurveType;
                if (curveType != null)
                {
                    preferred = curveType.PreferredJunctionType;
                }
            }
            catch
            {
                preferred = JunctionType.Tee;
            }

            if (preferred == JunctionType.Tap)
            {
                if (TryInsertTakeoff(document, cBranchStart, hostCurve, createdFittingIds, out fittingNote))
                {
                    return;
                }

                if (TryInsertTee(document, hostCurve, branchCurve, branchPoint, createdFittingIds, out fittingNote))
                {
                    return;
                }
            }
            else
            {
                if (TryInsertTee(document, hostCurve, branchCurve, branchPoint, createdFittingIds, out fittingNote))
                {
                    return;
                }

                if (TryInsertTakeoff(document, cBranchStart, hostCurve, createdFittingIds, out fittingNote))
                {
                    return;
                }
            }

            throw new InvalidOperationException("Could not insert a branch tee or takeoff on the host run.");
        }

        private static bool TryInsertTakeoff(
            Document document,
            Connector cBranchStart,
            MEPCurve hostCurve,
            List<ElementId> createdFittingIds,
            out string fittingNote)
        {
            fittingNote = null;
            using (SubTransaction sub = new SubTransaction(document))
            {
                sub.Start();
                try
                {
                    FamilyInstance takeoff = document.Create.NewTakeoffFitting(cBranchStart, hostCurve);
                    if (takeoff != null)
                    {
                        sub.Commit();
                        createdFittingIds.Add(takeoff.Id);
                        fittingNote = "takeoff inserted";
                        return true;
                    }

                    sub.RollBack();
                }
                catch
                {
                    if (sub.HasStarted())
                    {
                        sub.RollBack();
                    }
                }
            }

            return false;
        }

        private static bool TryInsertTee(
            Document document,
            MEPCurve hostCurve,
            MEPCurve branchCurve,
            XYZ branchPoint,
            List<ElementId> createdFittingIds,
            out string fittingNote)
        {
            fittingNote = null;
            using (SubTransaction sub = new SubTransaction(document))
            {
                sub.Start();
                try
                {
                    ElementId secondPieceId = ElementId.InvalidElementId;
                    if (hostCurve is Pipe)
                    {
                        secondPieceId = PlumbingUtils.BreakCurve(document, hostCurve.Id, branchPoint);
                    }
                    else if (hostCurve is Duct)
                    {
                        secondPieceId = MechanicalUtils.BreakCurve(document, hostCurve.Id, branchPoint);
                    }

                    if (secondPieceId == null || secondPieceId == ElementId.InvalidElementId)
                    {
                        sub.RollBack();
                        return false;
                    }

                    document.Regenerate();

                    Element secondPiece = document.GetElement(secondPieceId);
                    Connector cMain1 = FindConnectorNear(hostCurve, branchPoint, 2.0, false);
                    Connector cMain2 = FindConnectorNear(secondPiece, branchPoint, 2.0, false);
                    Connector cBranch = FindConnectorNear(branchCurve, branchPoint, 2.0, true);

                    if (cMain1 == null || cMain2 == null || cBranch == null)
                    {
                        sub.RollBack();
                        return false;
                    }

                    if (cMain1.IsConnectedTo(cMain2))
                    {
                        cMain1.DisconnectFrom(cMain2);
                    }

                    FamilyInstance tee = document.Create.NewTeeFitting(cMain1, cMain2, cBranch);
                    if (tee != null)
                    {
                        sub.Commit();
                        createdFittingIds.Add(tee.Id);
                        fittingNote = "tee inserted";
                        return true;
                    }

                    sub.RollBack();
                }
                catch
                {
                    if (sub.HasStarted())
                    {
                        sub.RollBack();
                    }
                }
            }

            return false;
        }

        private static void AlignVerticalDuctCrossSection(
            Document document,
            Connector cPrev,
            Duct verticalDuct,
            Connector cNewStart,
            XYZ start,
            XYZ end)
        {
            try
            {
                XYZ d2 = Vec.Unit(Vec.Sub(end, start));
                XYZ c1BasisX = cPrev.CoordinateSystem.BasisX;
                XYZ c2BasisX = cNewStart.CoordinateSystem.BasisX;

                // Project incoming Width axis perpendicular to the vertical duct centerline.
                XYZ targetX = Vec.Unit(Vec.Sub(c1BasisX, Vec.Mul(d2, Vec.Dot(c1BasisX, d2))));
                if (Vec.IsZero(targetX, 1e-6))
                {
                    return;
                }

                double cos = Math.Max(-1.0, Math.Min(1.0, Vec.Dot(c2BasisX, targetX)));
                double sin = Vec.Dot(d2, Vec.Cross(c2BasisX, targetX));
                double angle = Math.Atan2(sin, cos);

                if (Math.Abs(angle) > 1e-4)
                {
                    Line axis = Line.CreateBound(start, end);
                    ElementTransformUtils.RotateElement(document, verticalDuct.Id, axis, angle);
                    document.Regenerate();
                }
            }
            catch
            {
                // Keep unrotated duct if alignment cannot be applied.
            }
        }

        private static bool TrySwapRectDuctAndInsertElbow(
            Document document,
            Connector cPrev,
            Duct horizontalDuct,
            XYZ start,
            out ElementId elbowId)
        {
            elbowId = ElementId.InvalidElementId;
            Parameter wParam = horizontalDuct.get_Parameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM);
            Parameter hParam = horizontalDuct.get_Parameter(BuiltInParameter.RBS_CURVE_HEIGHT_PARAM);
            if (wParam == null || hParam == null || wParam.IsReadOnly || hParam.IsReadOnly)
            {
                return false;
            }

            double w = wParam.AsDouble();
            double h = hParam.AsDouble();
            if (Math.Abs(w - h) < 1e-4)
            {
                return false;
            }

            using (SubTransaction sub = new SubTransaction(document))
            {
                sub.Start();
                try
                {
                    wParam.Set(h);
                    hParam.Set(w);
                    document.Regenerate();

                    Connector cNew = FindConnectorNear(horizontalDuct, start, 2.0, true);
                    if (cNew != null)
                    {
                        FamilyInstance elbow = document.Create.NewElbowFitting(cPrev, cNew);
                        if (elbow != null)
                        {
                            sub.Commit();
                            elbowId = elbow.Id;
                            return true;
                        }
                    }

                    sub.RollBack();
                }
                catch
                {
                    if (sub.HasStarted())
                    {
                        sub.RollBack();
                    }
                }
            }

            return false;
        }

        private static bool AreSameSize(Connector a, Connector b)
        {
            const double tol = 1e-3;
            try
            {
                if (a.Shape != b.Shape)
                {
                    return false;
                }

                if (a.Shape == ConnectorProfileType.Round)
                {
                    return Math.Abs(a.Radius - b.Radius) <= tol;
                }

                return Math.Abs(a.Width - b.Width) <= tol && Math.Abs(a.Height - b.Height) <= tol;
            }
            catch
            {
                return true;
            }
        }

        private static IEnumerable<Connector> CastConnectors(ConnectorSet set)
        {
            if (set == null)
            {
                yield break;
            }

            foreach (Connector c in set)
            {
                if (IsRoutableConnector(c))
                {
                    yield return c;
                }
            }
        }

        /// <summary>
        /// Restores the trimmed endpoint of a previous pipe/duct back to <paramref name="targetEndPoint"/>
        /// after an elbow fitting between it and an undone segment has been deleted.
        /// </summary>
        public static void RestoreTrimmedEndpoint(Document document, ElementId curveElementId, XYZ targetEndPoint)
        {
            if (document == null || curveElementId == null || curveElementId == ElementId.InvalidElementId || targetEndPoint == null)
            {
                return;
            }

            try
            {
                MEPCurve curveElement = document.GetElement(curveElementId) as MEPCurve;
                LocationCurve loc = curveElement == null ? null : curveElement.Location as LocationCurve;
                Line line = loc == null ? null : loc.Curve as Line;
                if (line == null)
                {
                    return;
                }

                XYZ p0 = line.GetEndPoint(0);
                XYZ p1 = line.GetEndPoint(1);
                double d0 = Vec.Distance(p0, targetEndPoint);
                double d1 = Vec.Distance(p1, targetEndPoint);

                if (d1 <= d0 && Vec.Distance(p0, targetEndPoint) > SegmentFactory.MinimumLength)
                {
                    loc.Curve = Line.CreateBound(p0, targetEndPoint);
                }
                else if (d0 < d1 && Vec.Distance(targetEndPoint, p1) > SegmentFactory.MinimumLength)
                {
                    loc.Curve = Line.CreateBound(targetEndPoint, p1);
                }
            }
            catch
            {
                // Best-effort trim restoration; never block Undo.
            }
        }
    }
}
