using CloudinaryDotNet;
using CloudinaryDotNet.Actions;
using MusicDB.WebApi.Utils;

namespace MusicDB.WebApi.Services;

public class CloudinaryService
{
    private readonly Cloudinary _cloudinary;

    public CloudinaryService(CloudinarySettings settings)
    {
        var account = new Account(settings.CloudName, settings.ApiKey, settings.ApiSecret);
        _cloudinary = new Cloudinary(account);
    }

    public async Task<string?> UploadImagemAsync(IFormFile? imagem, string pasta = "musicdb/imagens")
    {
        if (imagem == null || imagem.Length == 0)
            return null;

        await using var stream = imagem.OpenReadStream();

        var uploadParams = new ImageUploadParams
        {
            File = new FileDescription(imagem.FileName, stream),
            Folder = pasta
        };

        var resultado = await _cloudinary.UploadAsync(uploadParams);

        if (resultado.Error != null)
            throw new Exception($"Erro no upload da imagem: {resultado.Error.Message}");

        return resultado.SecureUrl.ToString();
    }

    public async Task<string?> UploadAudioAsync(IFormFile? arquivoAudio, string pasta = "musicdb/audios")
    {
        if (arquivoAudio == null || arquivoAudio.Length == 0)
            return null;

        await using var stream = arquivoAudio.OpenReadStream();

        var uploadParams = new VideoUploadParams
        {
            File = new FileDescription(arquivoAudio.FileName, stream),
            Folder = pasta
        };

        var resultado = await _cloudinary.UploadAsync(uploadParams);

        if (resultado.Error != null)
            throw new Exception($"Erro no upload do áudio: {resultado.Error.Message}");

        return resultado.SecureUrl.ToString();
    }

    public async Task ExcluirArquivoAsync(string? urlArquivo, bool ehAudio = false)
    {
        if (string.IsNullOrWhiteSpace(urlArquivo))
            return;

        var publicId = ExtrairPublicId(urlArquivo);
        if (string.IsNullOrWhiteSpace(publicId))
            return;

        var deletionParams = new DeletionParams(publicId)
        {
            ResourceType = ehAudio ? ResourceType.Video : ResourceType.Image
        };

        await _cloudinary.DestroyAsync(deletionParams);
    }

    private static string? ExtrairPublicId(string url)
    {
        // Exemplo de URL: https://res.cloudinary.com/cloud/video/upload/v1796415621/musicdb/audios/arquivo.mp3
        var marcador = "/upload/";
        var indiceUpload = url.IndexOf(marcador, StringComparison.OrdinalIgnoreCase);
        if (indiceUpload == -1)
            return null;

        var caminhoPosUpload = url[(indiceUpload + marcador.Length)..];

        // Remove o segmento de versão (ex: "v1796415621/")
        var indiceBarra = caminhoPosUpload.IndexOf('/');
        if (indiceBarra != -1 && caminhoPosUpload.StartsWith('v'))
        {
            caminhoPosUpload = caminhoPosUpload[(indiceBarra + 1)..];
        }

        // Remove a extensão do arquivo (.jpg, .png, .mp3)
        var indicePonto = caminhoPosUpload.LastIndexOf('.');
        return indicePonto != -1 ? caminhoPosUpload[..indicePonto] : caminhoPosUpload;
    }
}