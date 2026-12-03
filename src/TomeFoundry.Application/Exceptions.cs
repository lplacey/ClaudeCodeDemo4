namespace TomeFoundry.Application;

public class NotFoundException(string message) : Exception(message);

public class ForbiddenException(string message) : Exception(message);

public class AppValidationException(string message) : Exception(message);

/// <summary>Raised when a save collides with a change made by someone else (rowversion mismatch).</summary>
public class ConcurrencyException(string message) : Exception(message);
