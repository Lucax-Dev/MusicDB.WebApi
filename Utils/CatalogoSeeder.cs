using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MusicDB.WebApi.Context;
using MusicDB.WebApi.Models;

namespace MusicDB.WebApi.Utils;

public static class CatalogoSeeder
{
    private record LoteBuscaSeed(string TermoBusca, int Quantidade, string[] Generos);

    public static async Task PopularCatalogoAsync(MusicDbContext context, ILogger logger)
    {
        const int metaTotalMusicas = 100;

        int totalAtual = await context.Musica.CountAsync();
        if (totalAtual >= metaTotalMusicas)
            return;

        logger.LogInformation(
            "Catálogo com {Atual} músicas. Buscando lotes no iTunes e LRCLIB até atingir {Meta}...",
            totalAtual,
            metaTotalMusicas
        );

        var lotes = new List<LoteBuscaSeed>
        {
            new("The Weeknd", 8, ["POP", "Eletrônica"]),
            new("Dua Lipa", 7, ["POP"]),
            new("Daft Punk", 8, ["Eletrônica", "POP"]),
            new("Queen", 8, ["Rock"]),
            new("Legião Urbana", 8, ["Rock", "MPB"]),
            new("Metallica", 8, ["Heavy metal", "Rock"]),
            new("Kendrick Lamar", 8, ["Hip-Hop"]),
            new("Matuê", 8, ["Trap", "Hip-Hop"]),
            new("Chico Buarque", 8, ["MPB"]),
            new("Anitta", 8, ["Funk", "POP"]),
            new("Luiz Gonzaga", 8, ["Forró", "MPB"]),
            new("Frank Sinatra", 8, ["Jazz"]),
            new("Bob Marley", 8, ["Reggae"])
        };

        // 1. Garante todos os gêneros sem duplicar (ignorando maiúsculas/minúsculas)
        var generosExistentes = await context.Genero.ToListAsync();
        var mapaGeneros = generosExistentes.ToDictionary(
            g => g.Nome.Trim(),
            g => g,
            StringComparer.OrdinalIgnoreCase
        );

        foreach (var nomeGenero in lotes.SelectMany(l => l.Generos).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!mapaGeneros.ContainsKey(nomeGenero))
            {
                var novoGenero = new Genero { Nome = Truncar(nomeGenero, 100) };
                context.Genero.Add(novoGenero);
                mapaGeneros[nomeGenero] = novoGenero;
            }
        }

        await context.SaveChangesAsync();

        // 2. Consulta iTunes em lote + LRCLIB para letras
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GrooveBox-WebApi/1.0");

        var titulosJaNoBanco = (await context.Musica
            .Select(m => m.Titulo.ToLower())
            .ToListAsync())
            .ToHashSet();

        int adicionadas = 0;

        foreach (var lote in lotes)
        {
            if (totalAtual + adicionadas >= metaTotalMusicas)
                break;

            try
            {
                // Pede um pouco a mais (Quantidade + 4) para compensar eventuais faixas repetidas
                var faixasItunes = await BuscarLoteItunesAsync(http, lote.TermoBusca, lote.Quantidade + 4);
                int adicionadasNesteLote = 0;

                foreach (var dados in faixasItunes)
                {
                    if (adicionadasNesteLote >= lote.Quantidade || totalAtual + adicionadas >= metaTotalMusicas)
                        break;

                    var titulo = Truncar(dados.Titulo, 100);
                    if (titulosJaNoBanco.Contains(titulo.ToLower()))
                        continue;

                    var artista = Truncar(dados.Artista, 100);
                    var album = string.IsNullOrWhiteSpace(dados.Album)
                        ? null
                        : Truncar(dados.Album, 100);

                    var letra = await BuscarLetraAsync(http, dados.Artista, dados.Titulo);

                    var musica = new Musica
                    {
                        Titulo = titulo,
                        Artista = artista,
                        Album = album,
                        DataLancamento = dados.DataLancamento,
                        Duracao = dados.DuracaoSegundos > 0 ? dados.DuracaoSegundos : 180,
                        ImagemCapa = dados.ImagemCapa,
                        Letra = letra,
                        UrlAudio = null
                    };

                    foreach (var nomeGen in lote.Generos)
                    {
                        if (mapaGeneros.TryGetValue(nomeGen, out var generoEntidade))
                        {
                            musica.IdGenero.Add(generoEntidade);
                        }
                    }

                    context.Musica.Add(musica);
                    titulosJaNoBanco.Add(titulo.ToLower());
                    adicionadas++;
                    adicionadasNesteLote++;

                    // Pequena pausa para não sobrecarregar a LRCLIB
                    await Task.Delay(120);
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Falha ao importar lote: {Termo}", lote.TermoBusca);
            }
        }

        if (adicionadas > 0)
        {
            await context.SaveChangesAsync();
            logger.LogInformation(
                "Seed concluído: +{Novas} músicas adicionadas (Total no banco: {Total}).",
                adicionadas,
                totalAtual + adicionadas
            );
        }
    }

    private sealed class ResultadoItunes
    {
        public string Titulo { get; init; } = "";
        public string Artista { get; init; } = "";
        public string? Album { get; init; }
        public DateOnly DataLancamento { get; init; }
        public int DuracaoSegundos { get; init; }
        public string? ImagemCapa { get; init; }
    }

    private static async Task<List<ResultadoItunes>> BuscarLoteItunesAsync(HttpClient http, string termo, int limite)
    {
        var lista = new List<ResultadoItunes>();
        var url = $"https://itunes.apple.com/search?term={Uri.EscapeDataString(termo)}&entity=song&limit={limite}";
        var response = await http.GetAsync(url);
        if (!response.IsSuccessStatusCode) return lista;

        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);

        if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            return lista;

        foreach (var track in results.EnumerateArray())
        {
            var titulo = track.TryGetProperty("trackName", out var tProp) ? tProp.GetString() : null;
            var artista = track.TryGetProperty("artistName", out var aProp) ? aProp.GetString() : null;

            if (string.IsNullOrWhiteSpace(titulo) || string.IsNullOrWhiteSpace(artista))
                continue;

            // Ignora versões karaoke ou tributos genéricos
            if (artista.Contains("Karaoke", StringComparison.OrdinalIgnoreCase) ||
                titulo.Contains("Karaoke", StringComparison.OrdinalIgnoreCase))
                continue;

            var album = track.TryGetProperty("collectionName", out var cProp) ? cProp.GetString() : null;

            var duracaoMs = track.TryGetProperty("trackTimeMillis", out var dProp) && dProp.ValueKind == JsonValueKind.Number
                ? dProp.GetInt64()
                : 180_000;

            var dataLancamento = DateOnly.FromDateTime(DateTime.UtcNow);
            if (track.TryGetProperty("releaseDate", out var rProp) &&
                DateTime.TryParse(rProp.GetString(), out var dt))
            {
                dataLancamento = DateOnly.FromDateTime(dt);
            }

            string? capa = null;
            if (track.TryGetProperty("artworkUrl100", out var imgProp))
            {
                capa = imgProp.GetString()?.Replace("100x100bb", "600x600bb");
            }

            lista.Add(new ResultadoItunes
            {
                Titulo = titulo,
                Artista = artista,
                Album = album,
                DataLancamento = dataLancamento,
                DuracaoSegundos = (int)(duracaoMs / 1000),
                ImagemCapa = capa
            });
        }

        return lista;
    }

    private static async Task<string> BuscarLetraAsync(HttpClient http, string artista, string titulo)
    {
        try
        {
            var urlGet = $"https://lrclib.net/api/get?artist_name={Uri.EscapeDataString(artista)}&track_name={Uri.EscapeDataString(titulo)}";
            var respGet = await http.GetAsync(urlGet);

            if (respGet.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await respGet.Content.ReadAsStringAsync());
                if (doc.RootElement.TryGetProperty("plainLyrics", out var lyricsProp))
                {
                    var texto = lyricsProp.GetString();
                    if (!string.IsNullOrWhiteSpace(texto))
                        return texto.Trim();
                }
            }

            var query = $"{titulo} {artista}";
            var urlSearch = $"https://lrclib.net/api/search?q={Uri.EscapeDataString(query)}";
            var respSearch = await http.GetAsync(urlSearch);

            if (respSearch.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await respSearch.Content.ReadAsStringAsync());
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        if (item.TryGetProperty("plainLyrics", out var lyricsProp))
                        {
                            var texto = lyricsProp.GetString();
                            if (!string.IsNullOrWhiteSpace(texto))
                                return texto.Trim();
                        }
                    }
                }
            }
        }
        catch
        {
            // Mantém fallback caso a rede oscile em alguma faixa
        }

        return $"Letra de \"{titulo}\" — {artista}.\n(Letra completa não localizada automaticamente.)";
    }

    private static string Truncar(string valor, int maxLength)
    {
        if (string.IsNullOrEmpty(valor)) return valor;
        return valor.Length <= maxLength ? valor : valor[..maxLength];
    }
}