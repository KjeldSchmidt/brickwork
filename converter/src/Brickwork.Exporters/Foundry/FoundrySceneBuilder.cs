using System.Text.Json;
using System.Text.Json.Nodes;
using Brickwork.Core.Export;
using Brickwork.Core.Foundry;
using Brickwork.Core.Models;

namespace Brickwork.Exporters.Foundry;

internal static class FoundrySceneBuilder
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    public static async Task WriteAsync(MapDocument map, Stream destination, CancellationToken cancellationToken)
    {
        var canvas = FoundryExportCanvas.FromMap(map);

        var scene = LoadTemplate();
        scene["name"] = map.Name;
        scene["width"] = canvas.Width;
        scene["height"] = canvas.Height;

        if (canvas.GridSize is int gridSize &&
            scene["grid"] is JsonObject grid)
        {
            grid["size"] = gridSize;
        }

        var backgroundSrc = FoundryPaths.BuildBackgroundSrc(
            map.FoundryMapsDirectory,
            map.SourceFileName,
            map.Name);
        scene["background"] = new JsonObject { ["src"] = backgroundSrc };
        scene["thumb"] = backgroundSrc;

        var wallSegments = FoundryWallSegmentBuilder.BuildFromMap(map);
        scene["walls"] = new JsonArray(wallSegments.Select(ToWallJson).ToArray());

        var regions = FoundryRegionBuilder.BuildFromMap(map);
        scene["regions"] = new JsonArray(regions.Select(ToRegionJson).ToArray());

        var gridDistance = scene["grid"]?["distance"]?.GetValue<double>() ?? 5d;
        var lights = FoundryLightBuilder.BuildFromMap(map);
        scene["lights"] = new JsonArray(lights.Select(light => ToLightJson(light, gridDistance)).ToArray());

        await JsonSerializer.SerializeAsync(destination, scene, SerializerOptions, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Builds Foundry AmbientLight JSON: merges Brickwork-owned fields onto a preserved
    /// payload when present; otherwise emits the default template.
    /// </summary>
    internal static JsonObject ToLightJson(FoundryLight light, double gridDistance)
    {
        if (!string.IsNullOrWhiteSpace(light.PayloadJson) &&
            TryParseLightPayload(light.PayloadJson, out var payload))
        {
            OverlayLightFields(payload, light, gridDistance);
            return payload;
        }

        return CreateTemplateLightJson(light, gridDistance);
    }

    private static JsonObject LoadTemplate()
    {
        using var stream = typeof(FoundrySceneBuilder).Assembly
            .GetManifestResourceStream("Brickwork.Exporters.Foundry.FoundrySceneTemplate.json")
            ?? throw new InvalidOperationException("Missing embedded Foundry scene template.");

        return JsonNode.Parse(stream)?.AsObject()
            ?? throw new InvalidOperationException("Failed to parse Foundry scene template.");
    }

    private static JsonObject ToWallJson(FoundryWallSegment segment)
    {
        return new JsonObject
        {
            ["levels"] = new JsonArray("defaultLevel0000"),
            ["light"] = segment.Light,
            ["move"] = segment.Move,
            ["sight"] = segment.Sight,
            ["sound"] = segment.Sound,
            ["dir"] = 0,
            ["door"] = segment.Door,
            ["ds"] = 0,
            ["threshold"] = new JsonObject
            {
                ["light"] = segment.ThresholdLight,
                ["sight"] = segment.ThresholdSight,
                ["sound"] = segment.ThresholdSound,
                ["attenuation"] = segment.ThresholdAttenuation,
            },
            ["animation"] = null,
            ["flags"] = new JsonObject(),
            ["c"] = new JsonArray(segment.X0, segment.Y0, segment.X1, segment.Y1),
            ["_id"] = FoundryIdGenerator.Create(),
        };
    }

    private static JsonObject CreateTemplateLightJson(FoundryLight light, double gridDistance) =>
        new()
        {
            ["_id"] = FoundryIdGenerator.Create(),
            ["x"] = light.X,
            ["y"] = light.Y,
            ["elevation"] = 0,
            ["rotation"] = 0,
            ["levels"] = new JsonArray("defaultLevel0000"),
            ["walls"] = true,
            ["vision"] = false,
            ["config"] = new JsonObject
            {
                ["negative"] = false,
                ["priority"] = 0,
                ["alpha"] = 0.5,
                ["angle"] = 360,
                ["bright"] = light.BrightSquares * gridDistance,
                ["dim"] = light.DimSquares * gridDistance,
                ["color"] = light.Color,
                ["coloration"] = 1,
                ["attenuation"] = 0.5,
                ["luminosity"] = 0.5,
                ["saturation"] = 0,
                ["contrast"] = 0,
                ["shadows"] = 0,
                ["animation"] = new JsonObject
                {
                    ["type"] = light.AnimationType,
                    ["speed"] = light.AnimationSpeed,
                    ["intensity"] = light.AnimationIntensity,
                    ["reverse"] = false,
                },
                ["darkness"] = new JsonObject
                {
                    ["min"] = 0,
                    ["max"] = 1,
                },
            },
            ["hidden"] = light.Hidden,
            ["flags"] = new JsonObject(),
        };

    private static bool TryParseLightPayload(string payloadJson, out JsonObject payload)
    {
        try
        {
            var node = JsonNode.Parse(payloadJson);
            if (node is JsonObject obj)
            {
                payload = obj;
                return true;
            }
        }
        catch (JsonException)
        {
            // Fall through to template path.
        }

        payload = null!;
        return false;
    }

    private static void OverlayLightFields(JsonObject payload, FoundryLight light, double gridDistance)
    {
        payload["x"] = light.X;
        payload["y"] = light.Y;
        payload["hidden"] = light.Hidden;

        if (payload["config"] is not JsonObject config)
        {
            config = new JsonObject();
            payload["config"] = config;
        }

        config["bright"] = light.BrightSquares * gridDistance;
        config["dim"] = light.DimSquares * gridDistance;
        config["color"] = light.Color;

        OverlayAnimation(config, light);
    }

    private static void OverlayAnimation(JsonObject config, FoundryLight light)
    {
        if (config["animation"] is not JsonObject animation)
        {
            animation = new JsonObject();
            config["animation"] = animation;
        }

        if (light.Animation != LightAnimation.None)
        {
            animation["type"] = light.AnimationType;
            animation["speed"] = light.AnimationSpeed;
            animation["intensity"] = light.AnimationIntensity;
            return;
        }

        string? payloadType = null;
        if (animation["type"] is JsonValue typeValue &&
            typeValue.GetValueKind() == JsonValueKind.String)
        {
            payloadType = typeValue.GetValue<string>();
        }

        if (LightAnimations.IsUnmappedFoundryType(payloadType))
        {
            // Keep exotic Foundry animation; still refresh speed/intensity from Brickwork.
            animation["speed"] = light.AnimationSpeed;
            animation["intensity"] = light.AnimationIntensity;
            return;
        }

        animation["type"] = null;
        animation["speed"] = light.AnimationSpeed;
        animation["intensity"] = light.AnimationIntensity;
    }

    private static JsonObject ToRegionJson(FoundryRegion region)
    {
        var behaviors = new JsonArray();
        if (region.WalkMovementCost is { } cost)
        {
            behaviors.Add(new JsonObject
            {
                ["name"] = region.Name,
                ["type"] = "modifyMovementCost",
                ["_id"] = FoundryIdGenerator.Create(),
                ["system"] = new JsonObject
                {
                    ["difficulties"] = new JsonObject
                    {
                        ["walk"] = cost,
                        ["fly"] = 1,
                        ["swim"] = 1,
                        ["burrow"] = 1,
                        ["deploy"] = cost,
                        ["travel"] = cost,
                    },
                },
                ["disabled"] = false,
                ["flags"] = new JsonObject(),
            });
        }

        return new JsonObject
        {
            ["name"] = region.Name,
            ["_id"] = FoundryIdGenerator.Create(),
            ["color"] = region.Color,
            ["shapes"] = new JsonArray(region.Shapes.Select(ToShapeJson).ToArray()),
            ["elevation"] = new JsonObject
            {
                ["bottom"] = 0,
                ["top"] = 20,
                ["topInclusive"] = false,
            },
            ["levels"] = new JsonArray("defaultLevel0000"),
            ["restriction"] = new JsonObject
            {
                ["enabled"] = false,
                ["type"] = "move",
                ["priority"] = 0,
            },
            ["attachment"] = new JsonObject
            {
                ["token"] = null,
            },
            ["behaviors"] = behaviors,
            ["visibility"] = 4,
            ["highlightMode"] = "shapes",
            ["displayMeasurements"] = false,
            ["hidden"] = false,
            ["locked"] = false,
            ["flags"] = new JsonObject(),
            ["_shapeConstraints"] = null,
            ["ownership"] = new JsonObject
            {
                ["default"] = 0,
            },
        };
    }

    private static JsonObject ToShapeJson(FoundryRegionPolygon shape) =>
        new()
        {
            ["type"] = "polygon",
            ["points"] = new JsonArray(shape.Points.Select(point => (JsonNode)point).ToArray()),
            ["hole"] = false,
            ["origin"] = null,
        };
}
