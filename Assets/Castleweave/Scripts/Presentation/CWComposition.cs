using System;
using System.Collections.Generic;
using CastlePCG.Documents;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using UnityEngine;

namespace Castleweave
{
    public static class CWComposition
    {
        public static CWPresentation Read(string json, CWCatalog catalog) =>
            CastleDocumentPresentation.Build(ReadDocument(json, catalog), catalog);

        public static CastleDocument ReadDocument(string json, CWCatalog catalog, int seed = 0)
        {
            using var reader = JsonReaderWriterFactory.CreateJsonReader(
                Encoding.UTF8.GetBytes(json), XmlDictionaryReaderQuotas.Max);
            var document = XElement.Load(reader);
            int width = Integer(Field(document, "width"));
            int depth = Integer(Field(document, "depth"));
            float step = Number(Field(document, "cell_m"));
            if (width <= 0 || depth <= 0 || step <= 0 ||
                Mathf.Abs(step - catalog.horizontalCellSize) > .001f)
                throw new InvalidDataException("Invalid composition dimensions or cell pitch.");
            if (Field(document, "row_zero").Value != "N" ||
                Field(document, "column_zero").Value != "W" ||
                Field(document, "origin").Value != "grid_center" ||
                Field(document, "rotation").Value != "positive around Blender +Z")
                throw new InvalidDataException("Unsupported composition coordinate convention.");

            var elements = new List<CastleElement>();
            int maxLevel = 0;
            var layers = Field(document, "layers");
            if (!layers.HasElements)
                throw new InvalidDataException("Composition has no layers.");
            foreach (var layer in layers.Elements())
            {
                if (!Enum.TryParse(layer.Name.LocalName, false, out CastleLayer semanticLayer) ||
                    semanticLayer.ToString() != layer.Name.LocalName)
                    throw new InvalidDataException("Unknown semantic layer: " + layer.Name);
                var rows = ArrayOf(layer, depth);
                for (int row = 0; row < depth; row++)
                {
                    var cells = ArrayOf(rows[row], width);
                    for (int col = 0; col < width; col++)
                    foreach (var entry in ArrayOf(cells[col]))
                    {
                        var module = catalog.Require(Field(entry, "id").Value);
                        int rotation = Integer(Field(entry, "rotation_deg"));
                        if (rotation % 90 != 0 || !module.rotations.Contains(rotation))
                            throw new InvalidDataException("Invalid rotation for " + module.id);
                        var offset = ArrayOf(Field(entry, "offset_xy_m"), 2);
                        float height = Number(Field(entry, "z_m"));
                        int level = Mathf.FloorToInt(height / catalog.floorHeight + .00001f);
                        maxLevel = Mathf.Max(maxLevel, level);
                        elements.Add(new CastleElement
                        {
                            instanceId = $"{semanticLayer}-{col}-{row}-{elements.Count}",
                            cell = new Vector3Int(col, level, depth - 1 - row),
                            layer = semanticLayer, state = CastleConnectivity.StateFor(module),
                            assetId = module.id, family = module.family, rotation = rotation,
                            visualHeight = height, offset = new Vector2(Number(offset[0]), Number(offset[1]))
                        });
                    }
                }
            }
            var origin = new Vector3(-width * step / 2, 0, -depth * step / 2);
            var result = new CastleDocument(Field(document, "id").Value, width, depth, maxLevel + 1,
                new CWMetricGrid(step, catalog.floorHeight), seed, origin);
            foreach (var item in elements) result.Add(item, catalog);
            return result;
        }

        private static XElement Field(XElement item, string name) =>
            item.Element(name) ?? throw new InvalidDataException("Missing composition field: " + name);

        private static XElement[] ArrayOf(XElement item, int length = -1)
        {
            if ((string)item.Attribute("type") != "array")
                throw new InvalidDataException("Expected array: " + item.Name);
            var values = item.Elements().ToArray();
            if (length >= 0 && values.Length != length)
                throw new InvalidDataException("Unexpected array length: " + item.Name);
            return values;
        }

        private static int Integer(XElement item) =>
            int.Parse(item.Value, NumberStyles.Integer, CultureInfo.InvariantCulture);

        private static float Number(XElement item)
        {
            float number = float.Parse(item.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
            if (float.IsNaN(number) || float.IsInfinity(number))
                throw new InvalidDataException("Non-finite composition value: " + item.Name);
            return number;
        }
    }
}
