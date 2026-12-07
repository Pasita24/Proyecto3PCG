using System;
using System.Collections.Generic;
using System.Linq;
using CastlePCG.Documents;
using Castleweave;
using UnityEngine;
using Object = UnityEngine.Object;

namespace CastlePCG.Generation
{
    public sealed class CastleDomainState
    {
        public CastleState? Semantic { get; }
        public CWModule Module { get; }
        public int Rotation { get; }
        public int Walls { get; }
        public int Paths { get; }
        public string Down => Module?.vertical.down ?? "OPEN";
        public string Up => Module?.vertical.up ?? "OPEN";
        public string Key => Semantic.HasValue ? $"{Semantic}:{Walls:X}:{Paths:X}:{Down}:{Up}" : "Empty";

        internal CastleDomainState(CWModule module, int rotation)
        {
            Module = module;
            Rotation = rotation;
            if (module == null) return;
            Semantic = CastleConnectivity.StateFor(module);
            for (int d = 0; d < 4; d++)
            {
                string port = CastleConnectivity.Port(module,(CastleDirection)d,rotation);
                if (port == "WALL") Walls |= 1 << d;
                if (port == "PATH") Paths |= 1 << d;
            }
        }
    }

    public sealed class CastleGenerationDomain
    {
        private readonly List<CastleDomainState> states = new List<CastleDomainState>();
        private readonly Dictionary<string,int> index = new Dictionary<string,int>(StringComparer.Ordinal);
        public CastleLayer Layer { get; }
        public IReadOnlyList<CastleDomainState> States => states.AsReadOnly();
        public CastleLearningModel Learning { get; private set; }

        private CastleGenerationDomain(CastleLayer layer)
        {
            Layer = layer;
            Register(new CastleDomainState(null,0));
        }

        public static CastleGenerationDomain Train(CWCatalog catalog, IEnumerable<CastleDocument> corpus, CastleLayer layer, bool contextualUpper = false)
        {
            if (catalog == null || corpus == null) throw new ArgumentException("Catalog and corpus are required.");
            if (layer is not (CastleLayer.Ground or CastleLayer.Architecture or CastleLayer.Upper))
                throw new ArgumentException("Only Ground, Architecture or an isolated Upper pass can be trained.");
            if (catalog.modules == null || catalog.modules.Any(m => m == null || string.IsNullOrWhiteSpace(m.id)) ||
                catalog.modules.Select(m => m.id).Distinct(StringComparer.Ordinal).Count() != catalog.modules.Length)
                throw new ArgumentException("Catalog must contain unique non-empty module IDs.");
            var documents = corpus.ToArray();
            if (documents.Length == 0 || documents.Any(d => d == null) ||
                documents.Select(d => d.Id).Distinct(StringComparer.Ordinal).Count() != documents.Length)
                throw new ArgumentException("Corpus must contain distinct valid document IDs.");
            var domain = new CastleGenerationDomain(layer);
            foreach (var m in catalog.modules.OrderBy(m=>m.id,StringComparer.Ordinal))
            {
                if ((layer == CastleLayer.Ground) != (m.category == "Terrain") ||
                    m.category is "Props" or "Nature" || m.prefab == null) continue;
                foreach (int turn in m.rotations.OrderBy(a=>a))
                    domain.Register(new CastleDomainState(m,turn));
            }

            var examples = new List<TrainingExampleSO>();
            var palette = ScriptableObject.CreateInstance<TilePaletteSO>();
            try
            {
                foreach (var doc in documents)
                {
                    if (CastleDocumentValidation.Inspect(doc,catalog).Any(i=>i.IsError))
                        throw new ArgumentException("Invalid example: " + doc.Id);
                    var records = doc.Elements.Where(e=>e.layer==layer).ToArray();
                    IEnumerable<int> levels = layer != CastleLayer.Upper ? Enumerable.Repeat(0,1) :
                        contextualUpper ? doc.Elements.Where(e => e.layer is CastleLayer.Architecture or CastleLayer.Upper)
                            .Select(e => e.cell.y + 1).Where(y => y < doc.Levels).Concat(records.Select(e => e.cell.y))
                            .Where(y => y > 0).Distinct().OrderBy(y => y) :
                        records.Select(e => e.cell.y).Distinct().OrderBy(y => y);
                    foreach (int level in levels)
                    {
                        var slice = records.Where(e=>e.cell.y==level).ToArray();
                        if (slice.Length == 0 && !(contextualUpper && layer == CastleLayer.Upper)) continue;
                        for (int q = 0; q < 4; q++)
                            examples.Add(domain.Sample(doc,slice,catalog,q));
                    }
                }
                for (int i = 0; i < domain.states.Count; i++)
                    palette.tiles.Add(new TileDefinition { id=i, tileName=domain.states[i].Key, isEmpty=i==0 });
                domain.Learning = new CastleLearningModel();
                if (!domain.Learning.Learn(palette,examples))
                    throw new ArgumentException(domain.Learning.StatusMessage);
                return domain;
            }
            finally
            {
                foreach (var sample in examples) Release(sample);
                Release(palette);
            }
        }

        private TrainingExampleSO Sample(CastleDocument doc,CastleElement[] slice,CWCatalog catalog,int q)
        {
            int width = q%2==0 ? doc.Width : doc.Depth;
            int depth = q%2==0 ? doc.Depth : doc.Width;
            var data = new int[checked(width*depth)];
            foreach (var item in slice)
            {
                if (string.IsNullOrEmpty(item.assetId))
                    throw new ArgumentException("Training requires an oriented variant for " + item.instanceId);
                var module = catalog.Require(item.assetId);
                int rotation = (item.rotation+90*q)%360;
                if (module.prefab == null || !module.rotations.Contains(rotation))
                    throw new ArgumentException("Training rotation or prefab unavailable: " + module.id);
                int fromX = item.cell.x, fromZ = item.cell.z;
                (int x,int z) = q switch
                {
                    0 => (fromX,fromZ),
                    1 => (doc.Depth-1-fromZ,fromX),
                    2 => (doc.Width-1-fromX,doc.Depth-1-fromZ),
                    _ => (fromZ,doc.Width-1-fromX)
                };
                data[z*width+x] = Register(new CastleDomainState(module,rotation));
            }
            var example = ScriptableObject.CreateInstance<TrainingExampleSO>();
            example.width=width; example.height=1; example.depth=depth; example.grid=data;
            return example;
        }

        private int Register(CastleDomainState state)
        {
            if (index.TryGetValue(state.Key,out int id)) return id;
            id=states.Count;
            index.Add(state.Key,id);
            states.Add(state);
            return id;
        }

        public int Resolve(CWModule module,int turn) =>
            index.TryGetValue(new CastleDomainState(module,turn).Key,out int id) ? id : -1;

        public bool GeometryAllows(int direction,int from,int to)
        {
            var a = states[from];
            var b = states[to];
            int d = 1 << direction, opposite = 1 << ((direction+2)%4);
            bool ap = (a.Paths&d)!=0, bp = (b.Paths&opposite)!=0;
            bool aw = (a.Walls&d)!=0, bw = (b.Walls&opposite)!=0;
            if (ap != bp) return false;
            if (aw == bw) return true;
            // A free tower socket can face open space. A curtain-wall socket cannot.
            return aw ? a.Semantic == CastleState.Tower : b.Semantic == CastleState.Tower;
        }

        public bool ExitsBoundary(int state,int direction)
        {
            var item=states[state];
            return (item.Walls&(1<<direction))==0 || item.Semantic==CastleState.Tower;
        }

        private static void Release(Object value)
        {
            if (Application.isPlaying) Object.Destroy(value);
            else Object.DestroyImmediate(value);
        }
    }
}
