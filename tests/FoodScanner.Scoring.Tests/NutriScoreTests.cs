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

    // Casos límite comprobados con la implementación de Open Food Facts del algoritmo de 2023
    // (lib/ProductOpener/Nutriscore.pm): umbrales con ">" salvo la proporción de saturadas en grasas, que usa ">=".

    [Theory]
    [InlineData(3.4, 0)]
    [InlineData(3.41, 1)]
    [InlineData(51, 14)]
    [InlineData(52, 15)]
    public void Los_umbrales_de_azucar_cuentan_solo_si_se_superan(double sugars, int expected) =>
        Assert.Equal(expected, NutriScore.Compute(new() { Sugars = (decimal)sugars }).NegativePoints);

    [Fact]
    public void En_grasas_la_proporcion_de_saturadas_cuenta_desde_el_umbral()
    {
        // 1 g de saturadas en 10 g de grasa = 10 % justo: 1 punto; 37 kJ de saturadas no llegan a 120: 0.
        var r = NutriScore.Compute(new() { Kind = NutriScoreKind.FatsOilsNuts, SaturatedFat = 1, Fat = 10 });
        Assert.Equal(1, r.NegativePoints);
    }

    [Fact]
    public void En_grasas_la_proteina_deja_de_contar_con_7_negativos()
    {
        // Saturadas 9 g (333 kJ: 2) y 16 % (1), sal 0,6 (3) = 6 negativos: cuenta la proteína.
        var six = NutriScore.Compute(new() { Kind = NutriScoreKind.FatsOilsNuts, SaturatedFat = 9, Fat = 56, Salt = 0.6m, Proteins = 20 });
        // Con sal 0,8 (4) son 7: ya no cuenta.
        var seven = NutriScore.Compute(new() { Kind = NutriScoreKind.FatsOilsNuts, SaturatedFat = 9, Fat = 56, Salt = 0.8m, Proteins = 20 });
        Assert.Equal(6, six.NegativePoints);
        Assert.Equal(7, six.PositivePoints);
        Assert.Equal(7, seven.NegativePoints);
        Assert.Equal(0, seven.PositivePoints);
    }

    [Fact]
    public void En_bebidas_la_proteina_cuenta_siempre()
    {
        // Batido de cacao: 280 kJ (6), azúcares 9,5 (8), saturadas 1,2 (1) = 15; proteína 3,2 (7): 8 -> D, no E.
        var r = NutriScore.Compute(new() { Kind = NutriScoreKind.Beverage, EnergyKj = 280, Sugars = 9.5m, SaturatedFat = 1.2m, Salt = 0.1m, Proteins = 3.2m });
        Assert.Equal(15, r.NegativePoints);
        Assert.Equal(7, r.PositivePoints);
        Assert.Equal('d', r.Grade);
    }

    [Theory]
    [InlineData(40, 0, 0)]
    [InlineData(50, 1, 2)]
    [InlineData(70, 2, 4)]
    [InlineData(81, 5, 6)]
    public void Puntos_de_fruta_verdura_y_legumbres(int pct, int food, int beverage)
    {
        Assert.Equal(food, NutriScore.Compute(new() { FruitVegLegumesPercent = pct }).PositivePoints);
        Assert.Equal(beverage, NutriScore.Compute(new() { Kind = NutriScoreKind.Beverage, FruitVegLegumesPercent = pct }).PositivePoints);
    }
}
