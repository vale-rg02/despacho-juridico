using DespachoJuridico.API.Services;
using Xunit;

namespace DespachoJuridico.Tests;

// Hallazgo real (3 dic 2026): una síntesis de ADISON inusualmente larga rompió
// el índice único de AcuerdosScrapeados (Postgres rechaza una entrada de
// índice btree de más de ~2704 bytes) y tiró el ciclo del scraper. El dedup
// ahora compara SintesisHash (MD5 de 32 caracteres) en vez de Sintesis
// completa -- estas pruebas cubren que ComputeSintesisHash es consistente y
// distingue textos distintos; el límite de tamaño del índice en sí no se
// puede reproducir con la base en memoria de estas pruebas, solo con Postgres
// real (ver docs/propuestas-tecnicas.md).
public class ComputeSintesisHashTests
{
    [Fact]
    public void MismoTexto_SiempreProduceLaMismaHuella()
    {
        var a = ScraperAcuerdosService.ComputeSintesisHash("Se admite la demanda.");
        var b = ScraperAcuerdosService.ComputeSintesisHash("Se admite la demanda.");

        Assert.Equal(a, b);
    }

    [Fact]
    public void TextosDistintos_ProducenHuellasDistintas()
    {
        var a = ScraperAcuerdosService.ComputeSintesisHash("Se admite la demanda.");
        var b = ScraperAcuerdosService.ComputeSintesisHash("Se tiene por contestada.");

        Assert.NotEqual(a, b);
    }

    [Fact]
    public void DiferenciaDeUnSoloCaracter_ProduceHuellaDistinta()
    {
        // Un acuerdo real y uno con una corrección mínima (ej. una coma) no
        // deben contarse como el mismo registro.
        var a = ScraperAcuerdosService.ComputeSintesisHash("Se admite.");
        var b = ScraperAcuerdosService.ComputeSintesisHash("Se admite,");

        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Formato_Son32CaracteresHexEnMinusculas()
    {
        var hash = ScraperAcuerdosService.ComputeSintesisHash("Cualquier texto de prueba, tan largo como haga falta.");

        Assert.Equal(32, hash.Length);
        Assert.Matches("^[0-9a-f]{32}$", hash);
    }

    [Fact]
    public void TextoMuyLargo_NoFallaYSigueProduciendo32Caracteres()
    {
        // Justo el caso que rompía el índice viejo -- una síntesis larguísima
        // ya no debe ser un problema para calcular la huella.
        var textoLargo = new string('x', 10_000);

        var hash = ScraperAcuerdosService.ComputeSintesisHash(textoLargo);

        Assert.Equal(32, hash.Length);
    }
}
