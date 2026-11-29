using Brickwork.Core.Models;

namespace Brickwork.Core.Export;

public sealed record FoundryLight(
    string Name,
    int X,
    int Y,
    double BrightSquares,
    double DimSquares,
    string Color,
    LightAnimation Animation,
    string? AnimationType,
    int AnimationSpeed,
    int AnimationIntensity,
    bool Hidden,
    string? PayloadJson);

/// <summary>Maps lights to Foundry canvas coordinates for export.</summary>
public static class FoundryLightBuilder
{
    public static IReadOnlyList<FoundryLight> BuildFromMap(MapDocument map)
    {
        var transform = FoundryExportCanvas.FromMap(map).Transform;
        return map.Lights
            .Where(light => light.DimRadius > 0 && (light.IsActive || light.FoundryPayloadJson is not null))
            .Select(light =>
            {
                var canvasPoint = transform.SceneToPreview(light.Position);
                return new FoundryLight(
                    light.DisplayName,
                    (int)Math.Round(canvasPoint.X),
                    (int)Math.Round(canvasPoint.Y),
                    Math.Max(0, light.BrightRadius),
                    Math.Max(0, light.DimRadius),
                    LightColors.Normalize(light.Color),
                    light.Animation,
                    LightAnimations.ToFoundryType(light.Animation),
                    Math.Clamp(light.AnimationSpeed, 1, 10),
                    Math.Clamp(light.AnimationIntensity, 1, 10),
                    Hidden: !light.IsActive,
                    PayloadJson: light.FoundryPayloadJson);
            })
            .ToList();
    }
}
