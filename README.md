# Trastobit Cocina · Catálogo de productos

Catálogo semanal de alimentos vendidos en España, con la nota de 0 a 100 de **Trastobit Cocina**
(app de Trastobit para escanear alimentos y llevar la despensa: <https://trastobit.com>).

La app lo descarga de la release `catalog-latest`:

    https://github.com/juanvalle-dev/trastobit-cocina-catalogo/releases/download/catalog-latest/catalog.db.gz

Se usa cuando el móvil no tiene conexión; con conexión, la app consulta Open Food Facts directamente.

## Qué hay aquí

- `src/FoodScanner.Scoring`: el motor de la nota. 50 % calidad nutricional (Nutri-Score), 25 % procesamiento (NOVA),
  25 % aditivos (riesgo de sobreexposición según la EFSA). Con un aditivo de riesgo alto la nota no pasa de 49.
  Sin datos suficientes no hay nota.
- `src/FoodScanner.Importer`: descarga el volcado de Open Food Facts y genera `catalog.db` (SQLite) en modo `--catalog`.
- `.github/workflows/catalog.yml`: lo ejecuta cada lunes y publica el resultado.

Este repositorio es una copia parcial del proyecto (solo lo necesario para generar el catálogo); el código de la app
no es público. No se aceptan cambios por aquí: las sugerencias, en <mailto:hola@trastobit.com>.

## Datos y licencia

Los datos proceden de [Open Food Facts](https://world.openfoodfacts.org), una base de datos colaborativa y abierta.

- El catálogo (`catalog.db`) es una base de datos derivada y se publica con la
  [Open Database License (ODbL) 1.0](https://opendatacommons.org/licenses/odbl/1-0/), como pide Open Food Facts.
- Los contenidos individuales de la base, con la [Database Contents License](https://opendatacommons.org/licenses/dbcl/1-0/).
- Open Food Facts no garantiza que los datos sean exactos ni completos; la nota es orientativa.

## Generarlo a mano

    dotnet test tests/FoodScanner.Scoring.Tests
    dotnet test tests/FoodScanner.Importer.Tests
    dotnet run --project src/FoodScanner.Importer -c Release -- --catalog out/catalog.db
