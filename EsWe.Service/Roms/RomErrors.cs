namespace EsWe.Service;

internal static partial class Api
{
    private static RomRow EditableRom(HttpContext c, string id)
    {
        try
        {
            return RequireRom(c, id, editable: true);
        }
        catch (ApiError error) when (error.Status == 403 && User(c).LibraryMode == 1)
        {
            throw new ApiError(403, RomErrors(c).Shared);
        }
    }

    private static (string Shared, string Mounted, string Limit) RomErrors(HttpContext c, int count = 0) =>
        PageTitles.Detect(c.Request) switch
        {
            "cs" => (
                "Používáte sdílenou knihovnu a nemůžete upravovat její obsah.",
                "Připojené ROM jsou jen pro čtení a nelze je smazat.",
                $"Přidáním těchto ROM by byl překročen maximální povolený počet {count} ROM."),
            "de" => (
                "Du verwendest eine geteilte Bibliothek und kannst deren Inhalte nicht ändern.",
                "Eingebundene ROMs sind schreibgeschützt und können nicht gelöscht werden.",
                $"Das Hinzufügen dieser ROMs würde die maximal erlaubte ROM-Anzahl von {count} überschreiten."),
            "es" => (
                "Estás usando una biblioteca compartida y no puedes modificar su contenido.",
                "Las ROM montadas son de solo lectura y no se pueden eliminar.",
                $"Agregar estos ROMs excedería el número máximo permitido de ROMs de {count}."),
            "fr" => (
                "Vous utilisez une bibliothèque partagée et ne pouvez pas modifier son contenu.",
                "Les ROM montées sont en lecture seule et ne peuvent pas être supprimées.",
                $"L’ajout de ces ROMs dépasserait le nombre maximal autorisé de ROMs de {count}."),
            "it" => (
                "Stai utilizzando una libreria condivisa e non puoi modificarne il contenuto.",
                "Le ROM montate sono di sola lettura e non possono essere eliminate.",
                $"L’aggiunta di queste ROMs supererebbe il numero massimo consentito di ROMs di {count}."),
            "ja" => (
                "共有ライブラリを使用しているため、その内容を変更できません。",
                "マウントされたROMは読み取り専用のため削除できません。",
                $"これらのROMを追加すると、最大許可ROM数{count}を超えてしまいます。"),
            "ko" => (
                "공유 라이브러리를 사용 중이므로 해당 내용을 수정할 수 없습니다.",
                "마운트된 ROM은 읽기 전용이므로 삭제할 수 없습니다.",
                $"이 ROM을 추가하면 최대 허용 ROM 수 {count}를 초과합니다."),
            "pt" => (
                "Você está usando uma biblioteca compartilhada e não pode modificar seu conteúdo.",
                "As ROMs montadas são somente leitura e não podem ser excluídas.",
                $"Adicionar esses ROMs excederia o número máximo permitido de ROMs de {count}."),
            "ru" => (
                "Вы используете общую библиотеку и не можете изменять её содержимое.",
                "ROM-файлы из подключённых папок доступны только для чтения, и их нельзя удалить.",
                $"Добавление этих ROMов превысит максимально допустимое количество ROMов {count}."),
            "zh-CN" => (
                "你正在使用共享库，无法修改其内容。",
                "挂载的 ROM 为只读，无法删除。",
                $"添加这些ROM将超过允许的最大ROM数量{count}。"),
            "zh-TW" => (
                "你正在使用共享庫，無法修改其內容。",
                "掛載的 ROM 為唯讀，無法刪除。",
                $"添加這些ROM將超過最大允許的ROM數量{count}。"),
            _ => (
                "You are using a shared library and cannot modify its contents.",
                "Mounted ROMs are read-only and cannot be deleted.",
                $"Adding these ROMs would exceed the maximum allowed ROM count of {count}.")
        };
}
