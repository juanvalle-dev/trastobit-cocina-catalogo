using FoodScanner.Scoring;

namespace FoodScanner.Scoring.Tests;

public class NutriScoreTests
{
    [Fact]
    public void Galletas_de_chocolate_son_E()
    {
        // 2010 kJ (5), azúcares 30 (8), saturadas 11 (10), sal 0,5 (2) = 25; proteína no cuenta (>= 11); fibra 3,1 (1).
        var r = NutriScore.Compute(new() { EnergyKj = 2010, Sugars = 30, SaturatedFat = 11, Salt = 0.5m, Fiber = 3.1m, Proteins = 6.5m });
        Assert.Equal(25, r.NegativePoints);
        Assert.Equal(1, r.PositivePoints);
        Assert.Equal('e', r.Grade);
    }

    [Fact]
    public void Legumbres_cocidas_son_A()
    {
        // Garbanzos cocidos: 480 kJ (1), azúcar 0,3, saturadas 0,3, sal 0,6 (2); proteína 7 (2), fibra 5 (2), legumbre 100 % (5).
        var r = NutriScore.Compute(new() { EnergyKj = 480, Sugars = 0.3m, SaturatedFat = 0.3m, Salt = 0.6m, Proteins = 7, Fiber = 5, FruitVegLegumesPercent = 100 });
        Assert.Equal(3, r.NegativePoints);
        Assert.Equal('a', r.Grade);
    }

    [Fact]
    public void Refresco_azucarado_es_E_y_el_light_C()
    {
        var cola = NutriScore.Compute(new() { Kind = NutriScoreKind.Beverage, EnergyKj = 180, Sugars = 10.6m });
        Assert.Equal('e', cola.Grade);

        var zero = NutriScore.Compute(new() { Kind = NutriScoreKind.Beverage, EnergyKj = 1, HasSweeteners = true });
        Assert.Equal(4, zero.Points);
        Assert.Equal('c', zero.Grade);
    }

    [Fact]
    public void Solo_el_agua_es_A_entre_las_bebidas()
    {
        Assert.Equal('a', NutriScore.Compute(new() { Kind = NutriScoreKind.Beverage, IsWater = true }).Grade);
        Assert.Equal('b', NutriScore.Compute(new() { Kind = NutriScoreKind.Beverage }).Grade);
    }

    [Fact]
    public void Aceite_de_oliva_es_B()
    {
        // Saturadas 14 g de 100 g: 518 kJ de saturadas (4) + proporción 14 % (1) = 5; aceite de oliva cuenta como 100 % (5).
        var r = NutriScore.Compute(new() { Kind = NutriScoreKind.FatsOilsNuts, EnergyKj = 3700, Fat = 100, SaturatedFat = 14, FruitVegLegumesPercent = 100 });
        Assert.Equal(5, r.NegativePoints);
        Assert.Equal(0, r.Points);
        Assert.Equal('b', r.Grade);
    }

    [Fact]
    public void Queso_cuenta_la_proteina_aunque_tenga_muchos_negativos()
    {
        var input = new NutriScoreInput { EnergyKj = 1600, SaturatedFat = 18, Salt = 1.6m, Proteins = 25 };
        var general = NutriScore.Compute(input);
        var cheese = NutriScore.Compute(input with { Kind = NutriScoreKind.Cheese });
        Assert.Equal(0, general.PositivePoints);
        Assert.Equal(7, cheese.PositivePoints);
        Assert.True(cheese.Points < general.Points);
    }

    [Fact]
    public void Carne_roja_limita_la_proteina_a_dos_puntos()
    {
        var r = NutriScore.Compute(new() { Kind = NutriScoreKind.RedMeat, EnergyKj = 700, SaturatedFat = 3, Salt = 0.1m, Proteins = 20 });
        Assert.Equal(2, r.PositivePoints);
    }
}
