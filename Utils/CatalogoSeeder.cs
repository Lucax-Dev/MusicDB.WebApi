using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MusicDB.WebApi.Context;
using MusicDB.WebApi.Models;

namespace MusicDB.WebApi.Utils;

public static class CatalogoSeeder
{
    private record FaixaSeed(string TermoBusca, string[] Generos);

    public static async Task PopularCatalogoAsync(MusicDbContext context, ILogger logger)
    {
        // Se já houver 5 ou mais músicas cadastradas, não roda novamente
        if (await context.Musica.CountAsync() >= 5)
            return;

        logger.LogInformation("Iniciando seed automático do catálogo via iTunes e LRCLIB...");

        var listaFaixas = new List<FaixaSeed>
        {
            // Pop
            new("Blinding Lights The Weeknd", ["Pop", "Eletrônica"]),
            new("As It Was Harry Styles", ["Pop"]),
            new("Levitating Dua Lipa", ["Pop"]),
            new("Flowers Miley Cyrus", ["Pop"]),

            // Rock
            new("Bohemian Rhapsody Queen", ["Rock"]),
            new("Smells Like Teen Spirit Nirvana", ["Rock"]),
            new("Do I Wanna Know Arctic Monkeys", ["Rock"]),
            new("Tempo Perdido Legião Urbana", ["Rock", "MPB"]),

            // Hip-Hop / Trap
            new("SICKO MODE Travis Scott", ["Trap", "Hip-Hop"]),
            new("HUMBLE Kendrick Lamar", ["Hip-Hop"]),
            new("God's Plan Drake", ["Hip-Hop", "Trap"]),
            new("Máquina do Tempo Matuê", ["Trap"]),

            // MPB
            new("Garota de Ipanema Tom Jobim", ["MPB", "Jazz"]),
            new("Construção Chico Buarque", ["MPB"]),
            new("O Mundo É Um Moinho Cartola", ["MPB"]),
            new("Aquarela Toquinho", ["MPB"]),

            // Funk
            new("Bum Bum Tam Tam MC Fioti", ["Funk"]),
            new("Vai Malandra Anitta", ["Funk", "Pop"]),
            new("Baile de Favela MC João", ["Funk"]),

            // Jazz
            new("Take Five Dave Brubeck", ["Jazz"]),
            new("Fly Me To The Moon Frank Sinatra", ["Jazz"]),

            // Reggae
            new("Three Little Birds Bob Marley", ["Reggae"]),
            new("Is This Love Bob Marley", ["Reggae"]),
            new("A Novidade Os Paralamas do Sucesso", ["Reggae", "Rock"])
        };

        // 1. Garante que todos os gêneros existam no banco sem duplicar (UQ_Genero_Nome)
        var generosExistentes = await context.Genero.ToListAsync();
        var mapaGeneros = generosExistentes.ToDictionary(
            g => g.Nome.Trim(),
            g => g,
            StringComparer.OrdinalIgnoreCase
        );

        var todosNomesGeneros = listaFaixas
            .SelectMany(f => f.Generos)
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var nomeGenero in todosNomesGeneros)
        {
            if (!mapaGeneros.ContainsKey(nomeGenero))
            {
                var novoGenero = new Genero { Nome = Truncar(nomeGenero, 100) };
                context.Genero.Add(novoGenero);
                mapaGeneros[nomeGenero] = novoGenero;
            }
        }

        await context.SaveChangesAsync();

        // 2. Consulta iTunes + LRCLIB para cada faixa
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GrooveBox-WebApi/1.0");

        var titulosJaNoBanco = await context.Musica
            .Select(m => m.Titulo.ToLower())
            .ToListAsync();

        int adicionadas = 0;

        foreach (var item in listaFaixas)
        {
            try
            {
                var dadosItunes = await BuscarNoItunesAsync(http, item.TermoBusca);
                if (dadosItunes is null)
                {
                    logger.LogWarning("Faixa não encontrada no iTunes: {Termo}", item.TermoBusca);
                    continue;
                }

                var titulo = Truncar(dadosItunes.Titulo, 100);
                if (titulosJaNoBanco.Contains(titulo.ToLower()))
                    continue;

                var artista = Truncar(dadosItunes.Artista, 100);
                var album = string.IsNullOrWhiteSpace(dadosItunes.Album)
                    ? null
                    : Truncar(dadosItunes.Album, 100);

                var letra = await BuscarLetraAsync(http, dadosItunes.Artista, dadosItunes.Titulo);

                var musica = new Musica
                {
                    Titulo = titulo,
                    Artista = artista,
                    Album = album,
                    DataLancamento = dadosItunes.DataLancamento,
                    Duracao = dadosItunes.DuracaoSegundos > 0 ? dadosItunes.DuracaoSegundos : 180,
                    ImagemCapa = dadosItunes.ImagemCapa,
                    Letra = letra,
                    UrlAudio = null // Deixa null para tocar prévia de 30s; admin sobe MP3 nas escolhidas
                };

                foreach (var nomeGen in item.Generos)
                {
                    if (mapaGeneros.TryGetValue(nomeGen, out var generoEntidade))
                    {
                        musica.IdGenero.Add(generoEntidade);
                    }
                }

                context.Musica.Add(musica);
                titulosJaNoBanco.Add(titulo.ToLower());
                adicionadas++;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Falha ao importar faixa: {Termo}", item.TermoBusca);
            }
        }

        if (adicionadas > 0)
        {
            await context.SaveChangesAsync();
            logger.LogInformation("Seed finalizado: {Qtd} músicas adicionadas com sucesso.", adicionadas);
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

    private static async Task<ResultadoItunes?> BuscarNoItunesAsync(HttpClient http, string termo)
    {
        var url = $"https://itunes.apple.com/search?term={Uri.EscapeDataString(termo)}&entity=song&limit=1";
        var response = await http.GetAsync(url);
        if (!response.IsSuccessStatusCode) return null;

        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);

        if (!doc.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0)
            return null;

        var track = results[0];

        var titulo = track.TryGetProperty("trackName", out var tProp) ? tProp.GetString() : null;
        var artista = track.TryGetProperty("artistName", out var aProp) ? aProp.GetString() : null;

        if (string.IsNullOrWhiteSpace(titulo) || string.IsNullOrWhiteSpace(artista))
            return null;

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

        return new ResultadoItunes
        {
            Titulo = titulo,
            Artista = artista,
            Album = album,
            DataLancamento = dataLancamento,
            DuracaoSegundos = (int)(duracaoMs / 1000),
            ImagemCapa = capa
        };
    }

    private static async Task<string> BuscarLetraAsync(HttpClient http, string artista, string titulo)
    {
        try
        {
            // Tentativa 1: busca exata na LRCLIB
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

            // Tentativa 2: busca aproximada caso o título do iTunes tenha "(Remastered)" ou "- Single"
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
            // Ignora falha pontual de rede e usa texto padrão abaixo
        }

        return $"Letra de \"{titulo}\" — {artista}.\n(Letra completa não localizada automaticamente.)";
    }

    private static string Truncar(string valor, int maxLength)
    {
        if (string.IsNullOrEmpty(valor)) return valor;
        return valor.Length <= maxLength ? valor : valor[..maxLength];
    }
}