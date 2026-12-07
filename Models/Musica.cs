using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace MusicDB.WebApi.Models;

public partial class Musica
{
    [Key]
    public int IdMusica { get; set; }

    public string? UrlAudio { get; set; }

    [StringLength(100)]
    [Unicode(false)]
    public string Titulo { get; set; } = null!;

    [StringLength(100)]
    [Unicode(false)]
    public string Artista { get; set; } = null!;

    [Unicode(false)]
    public string Letra { get; set; } = null!;

    [StringLength(100)]
    [Unicode(false)]
    public string? Album { get; set; }

    public DateOnly DataLancamento { get; set; }

    public int Duracao { get; set; }

    [Unicode(false)]
    public string? ImagemCapa { get; set; }

    [ForeignKey("IdMusica")]
    [InverseProperty("IdMusica")]
    public virtual ICollection<Genero> IdGenero { get; set; } = new List<Genero>();

    [ForeignKey("IdMusica")]
    [InverseProperty("IdMusica")]
    public virtual ICollection<Usuario> IdUsuario { get; set; } = new List<Usuario>();
}
