using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace BolaDetector.Infrastructure;

public static class IdentityWriteFailure
{
    public static bool IsUsernameCollision(Exception exception) =>
        exception is DbUpdateException { InnerException: MySqlException { Number: 1062 } duplicate } &&
        (duplicate.Message.EndsWith("for key 'AspNetUsers.UserNameIndex'", StringComparison.Ordinal) ||
         duplicate.Message.EndsWith("for key 'UserNameIndex'", StringComparison.Ordinal));

    public static bool IsPersistenceFailure(Exception exception) => exception is DbUpdateException or MySqlException;
}
