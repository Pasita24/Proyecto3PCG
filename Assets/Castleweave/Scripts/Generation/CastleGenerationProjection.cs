using System;
using System.Collections.Generic;
using System.Linq;
using CastlePCG.Documents;
using Castleweave;
using UnityEngine;

namespace CastlePCG.Generation
{
    /// <summary>One semantic slot on one floor, mapped to the original solvers' rectangular work array.</summary>
    internal sealed class CastleGenerationProjection
    {
        private readonly CastleDocument source;
        private readonly CastleGenerationRequest request;
        private readonly CWCatalog catalog;
        private readonly CastleGenerationDomain domain;
        private readonly CastleElement?[] original;
        private readonly bool[,] allowed;
        private readonly ILookup<Vector3Int, CastleElement> natural;
        public CastleMapData Work { get; }

        public CastleGenerationProjection(CastleDocument source,CastleGenerationRequest request,CWCatalog catalog,
            CastleGenerationDomain domain,CastleDocumentProposal result)
        {
            this.source=source; this.request=request; this.catalog=catalog; this.domain=domain;
            int size=source.Width*source.Depth;
            Work=new CastleMapData {width=source.Width,height=1,depth=source.Depth,cells=new int[size],
                selectedRegion=new bool[size],protectedCells=new bool[size]};
            original=new CastleElement?[size];
            allowed=new bool[size,domain.States.Count];
            var slots=source.Elements.ToLookup(item=>item.cell);
            natural=source.Elements.Where(e => e.layer == CastleLayer.Detail && e.state == CastleState.Nature)
                .ToLookup(e => e.cell);
            var attached=source.Elements.Where(e => e.layer == CastleLayer.Detail && !string.IsNullOrEmpty(e.hostId))
                .Select(e => e.hostId).ToHashSet(StringComparer.Ordinal);
            var legacy=LegacyVariants(result);
            for (int i=0;i<size;i++)
            {
                var cell=Cell(i);
                var item=slots[cell].Where(e=>CastleDocument.SameSlot(e.layer,request.Layer)).Select(e=>(CastleElement?)e).SingleOrDefault();
                original[i]=item;
                Work.cells[i]=Encode(item,legacy);
                var region=request.Region;
                bool selected=request.WholeLayer || region.HasValue && cell.x>=region.Value.Min.x &&
                    cell.x<=region.Value.Max.x && cell.z>=region.Value.Min.z && cell.z<=region.Value.Max.z;
                bool edit=selected && !source.IsProtected(cell) &&
                    (!item.HasValue || item.Value.layer==request.Layer && !item.Value.isProtected && !(request.RespectVariantPins && item.Value.variantPinned) &&
                        !(request.Procedural != null && attached.Contains(item.Value.instanceId)));
                Work.selectedRegion[i]=edit;
                Work.protectedCells[i]=!edit;
                if (!edit) continue;
                result.EditableCells++;
                for(int s=0;s<domain.States.Count;s++)
                    allowed[i,s]=Fits(cell,domain.States[s],slots);
            }
            if(result.EditableCells==0)
                throw new InvalidOperationException("No editable cells in this layer and region.");
            ValidateFixedContext(result);
        }

        private Dictionary<Vector3Int,(string id,int turn)> LegacyVariants(CastleDocumentProposal result)
        {
            var variants = new Dictionary<Vector3Int,(string,int)>();
            if (!source.Elements.Any(e=>e.fromLegacy)) return variants;
            var view=CastleDocumentPresentation.Build(source,catalog,null,out var issues);
            foreach (var issue in issues.Where(i=>i.Code==CastleIssueCode.LegacyWallWithoutPorts ||
                i.Code==CastleIssueCode.LegacyUnrepresented))
            {
                result.InheritedIssues++;
                result.diagnostics.Add("Inherited: " + issue);
            }
            foreach (var placement in view.pieces)
            {
                var local=placement.position-source.Origin;
                var cell=new Vector3Int(Mathf.FloorToInt(local.x/source.Grid.horizontal),
                    Mathf.RoundToInt(local.y/source.Grid.floor),Mathf.FloorToInt(local.z/source.Grid.horizontal));
                if (placement.layer!=request.Layer.ToString() || catalog.Find(placement.id)==null) continue;
                if (source.At(cell,request.Layer).Any(e=>e.fromLegacy && string.IsNullOrEmpty(e.assetId)))
                    variants[cell]=(placement.id,((Mathf.RoundToInt(-placement.rotation.eulerAngles.y/90)*90)%360+360)%360);
            }
            return variants;
        }

        private int Encode(CastleElement? element,Dictionary<Vector3Int,(string id,int turn)> legacy)
        {
            if (!element.HasValue) return 0;
            var item=element.Value;
            if (!string.IsNullOrEmpty(item.assetId)) return domain.Resolve(catalog.Require(item.assetId),item.rotation);
            return legacy.TryGetValue(item.cell,out var variant) ? domain.Resolve(catalog.Require(variant.id),variant.turn) : -1;
        }

        private bool Fits(Vector3Int cell,CastleDomainState state,ILookup<Vector3Int,CastleElement> slots)
        {
            for (int d=0;d<4;d++)
                if (!source.Contains(cell+CastleConnectivity.Offset((CastleDirection)d)) && !domain.ExitsBoundary(
                    domain.Resolve(state.Module,state.Rotation),d)) return false;
            if (request.Layer==CastleLayer.Ground)
            {
                if (request.CoordinatedContext && state.Paths!=0)
                {
                    var structure=slots[cell].Where(e=>e.layer==CastleLayer.Architecture).ToArray();
                    if (structure.Any(e=>e.state!=CastleState.Gate ||
                        (!string.IsNullOrEmpty(e.assetId) && (state.Paths & WallPorts(e))!=0)))
                        return false;
                }
                return state.Module==null || state.Module.category=="Terrain";
            }
            var below=slots[cell+Vector3Int.down].Where(e=>e.layer!=CastleLayer.Detail).ToArray();
            var above=slots[cell+Vector3Int.up].Where(e=>e.layer is CastleLayer.Upper or CastleLayer.Crown or CastleLayer.Architecture).ToArray();
            if (state.Module==null) return above.Length==0;
            if (state.Module.category!="Architecture" || state.Semantic is CastleState.Roof or CastleState.Battlement) return false;
            if (request.CoordinatedContext && request.Layer==CastleLayer.Architecture)
            {
                var ground=slots[cell].Where(e=>e.layer==CastleLayer.Ground).ToArray();
                if (cell.y==0 && ground.Length==0) return false;
                foreach (var tile in ground)
                    if (tile.state==CastleState.Path && (state.Semantic!=CastleState.Gate ||
                        (state.Walls & PathPorts(tile))!=0)) return false;
                if (state.Semantic is CastleState.Building or CastleState.Tower &&
                    slots[cell].Any(e=>e.layer==CastleLayer.Detail &&
                        (e.assetId?.StartsWith("SM_Nature_Tree",StringComparison.Ordinal) ?? false)))
                    return false;
            }
            if (request.Procedural != null)
            {
                if (request.Layer == CastleLayer.Upper &&
                    (cell.y == 0 || cell.y > request.Procedural.maximumUpperLevel ||
                     !below.Any(e => CastleContextGeometry.Supports(e, state.Module, state.Semantic.Value, catalog))))
                    return false;
                var pos = source.Origin + source.Grid.At(cell.x, cell.y, cell.z);
                var bounds = CastleContextGeometry.BoundsAt(pos, state.Rotation, state.Module);
                for (int dz = -2; dz <= 2; dz++)
                for (int dx = -2; dx <= 2; dx++)
                for (int y = Math.Max(0,cell.y-2); y <= cell.y; y++)
                    foreach (var item in natural[new Vector3Int(cell.x+dx,y,cell.z+dz)])
                        if (catalog.Find(item.assetId) is CWModule tree &&
                            CastleContextGeometry.Intersects(bounds, CastleContextGeometry.BoundsOf(source,item,tree)))
                            return false;
                if (above.Any(e => catalog.Find(e.assetId) is not CWModule sibling ||
                    (sibling.vertical.down != state.Up || sibling.vertical.down == "OPEN" &&
                        (e.state != CastleState.Wall || state.Semantic != CastleState.Wall)))) return false;
            }
            if (cell.y==0 && state.Down!="OPEN") return false;
            if (cell.y>0 && !below.Any(e=>CastleConnectivity.Supports(e.state) &&
                (state.Down=="OPEN" || !string.IsNullOrEmpty(e.assetId) && catalog.Require(e.assetId).vertical.up==state.Down)))
                return false;
            foreach (var sibling in above)
            {
                if (!CastleConnectivity.Supports(state.Semantic.Value)) return false;
                if (!string.IsNullOrEmpty(sibling.assetId))
                {
                    string needed=catalog.Require(sibling.assetId).vertical.down;
                    if (needed!="OPEN" && state.Up!=needed) return false;
                }
            }
            return true;
        }

        private int WallPorts(CastleElement element) => Ports(element,"WALL");
        private int PathPorts(CastleElement element) => Ports(element,"PATH");

        private int Ports(CastleElement element, string token)
        {
            if (string.IsNullOrEmpty(element.assetId)) return 0;
            var module=catalog.Require(element.assetId);
            int mask=0;
            for (int d=0;d<4;d++)
                if (CastleConnectivity.Port(module,(CastleDirection)d,element.rotation)==token) mask|=1<<d;
            return mask;
        }

        private void ValidateFixedContext(CastleDocumentProposal result)
        {
            for(int i=0;i<Work.TotalCells;i++)
            {
                for (int d=0;d<4;d++)
                {
                    if (!Neighbor(i,d,out int j)) continue;
                    bool a=Work.selectedRegion[i], b=Work.selectedRegion[j];
                    if (a && !b && Work.cells[j]<0)
                        throw new InvalidOperationException($"Unresolved fixed state adjacent to the region at {Cell(j)}.");
                    if (a || b || i>=j) continue;
                    int left=Work.cells[i], right=Work.cells[j];
                    if(left<0 || right<0 || !domain.GeometryAllows(d,left,right) ||
                        !domain.Learning.IsCompatible(d,left,right))
                    {
                        result.InheritedIssues++;
                        result.diagnostics.Add($"Inherited fixed pair {Cell(i)} → {Cell(j)}: unresolved, incompatible or unobserved.");
                    }
                }
            }
        }

        public bool Allows(int cell,int tile) => allowed[cell,tile];

        public bool Geometry(int direction, int from, int to)
        {
            if (!domain.GeometryAllows(direction, from, to)) return false;
            if (request.Procedural == null) return true;
            var left = domain.States[from];
            var right = domain.States[to];
            if (left.Module == null || right.Module == null) return true;
            var side = (CastleDirection)direction;
            return CastleConnectivity.Port(left.Module, side, left.Rotation) ==
                CastleConnectivity.Port(right.Module, CastleConnectivity.Opposite(side), right.Rotation);
        }

        public bool Validate(CastleMapData solved,PCGAlgorithm algorithm,CastleDocumentProposal result)
        {
            int invalid=0, unobserved=0;
            var counts=new Dictionary<string,int>(StringComparer.Ordinal);
            for(int i=0;i<Work.TotalCells;i++)
            {
                int a=solved.cells[i];
                string key=a<0 ? "Unresolved" : domain.States[a].Semantic?.ToString() ?? "Empty";
                counts[key]=counts.TryGetValue(key,out int count) ? count+1 : 1;
                if(Work.selectedRegion[i] && (a<0 || !Allows(i,a))) invalid++;
                for(int d=0;d<4;d++)
                {
                    if(!Neighbor(i,d,out int j) || i>=j || !Work.selectedRegion[i] && !Work.selectedRegion[j]) continue;
                    int b=solved.cells[j];
                    if(a<0 || b<0 || !Geometry(d,a,b)) invalid++;
                    else if(!domain.Learning.IsCompatible(d,a,b)) unobserved++;
                }
            }
            result.GeometryViolations=invalid;
            result.UnobservedTransitions=unobserved;
            result.Distribution=counts;
            if(invalid>0 || algorithm!=PCGAlgorithm.Markov && unobserved>0 && !(request.Procedural != null && request.Layer == CastleLayer.Upper))
            {
                result.Contradictions++;
                result.diagnostics.Add($"Rejected final grid: {invalid} geometry violations, {unobserved} unobserved transitions.");
                return false;
            }
            if(unobserved>0) result.diagnostics.Add($"{algorithm}: {unobserved} unobserved horizontal transitions; geometry passed.");
            return true;
        }

        public CastleDocument Materialize(CastleMapData solved,CastleDocumentProposal result)
        {
            var candidate=source.DeepCopy();
            var ids=new HashSet<string>(candidate.Elements.Select(e=>e.instanceId),StringComparer.Ordinal);
            for(int i=0;i<Work.TotalCells;i++)
            {
                if(!Work.selectedRegion[i] || solved.cells[i]==Work.cells[i]) continue;
                var cell=Cell(i);
                var old=original[i];
                var state=domain.States[solved.cells[i]];
                if(state.Module==null)
                {
                    if(old.HasValue) candidate.Remove(old.Value.instanceId);
                }
                else
                {
                    string id=old?.instanceId ?? $"pcg-{request.Layer}-{cell.x}-{cell.y}-{cell.z}";
                    if(!old.HasValue) while(!ids.Add(id)) id+="-";
                    var item=new CastleElement
                    {
                        instanceId=id,cell=cell,layer=request.Layer,state=state.Semantic.Value,
                        assetId=state.Module.id,family=state.Module.family,rotation=state.Rotation,
                        visualHeight=cell.y*source.Grid.floor
                    };
                    if(old.HasValue) candidate.Replace(id,item,catalog);
                    else candidate.Add(item,catalog);
                }
                result.changedCells.Add(cell);
            }
            return candidate;
        }

        private Vector3Int Cell(int i) => new Vector3Int(i%source.Width,request.Level,i/source.Width);
        private bool Neighbor(int i,int direction,out int index)
        {
            var cell=Cell(i)+CastleConnectivity.Offset((CastleDirection)direction);
            index=cell.z*source.Width+cell.x;
            return source.Contains(cell);
        }
    }
}
