using System.Reflection;
using System.Text.Json;

namespace Mochi.Backend.Commands
{
    internal static class CommandArgumentParser
    {
        public static object Parse(Type argumentType, string[] values)
        {
            var constructor = argumentType.GetConstructors().Single();
            var parameters = constructor.GetParameters();
            var arguments = new object?[parameters.Length];
            var valueIndex = 0;

            for (var index = 0; index < parameters.Length; index++)
            {
                var parameter = parameters[index];
                if (parameter.ParameterType == typeof(string[]) &&
                    index == parameters.Length - 1)
                {
                    arguments[index] = values[valueIndex..];
                    valueIndex = values.Length;
                    continue;
                }

                if (valueIndex < values.Length)
                {
                    arguments[index] = ConvertValue(
                        parameter.ParameterType, values[valueIndex++]);
                }
                else if (parameter.HasDefaultValue)
                {
                    arguments[index] = parameter.DefaultValue;
                }
                else
                {
                    throw new ArgumentException(
                        $"{argumentType.Name} is missing argument '{parameter.Name}'.");
                }
            }

            if (valueIndex < values.Length)
            {
                throw new ArgumentException(
                    $"{argumentType.Name} received too many arguments.");
            }

            return constructor.Invoke(arguments);
        }

        private static object? ConvertValue(Type type, string value)
        {
            if (type == typeof(string))
            {
                return value;
            }
            if (type == typeof(bool))
            {
                return bool.Parse(value);
            }
            if (type == typeof(int))
            {
                return int.Parse(value);
            }
            if (type == typeof(long))
            {
                return long.Parse(value);
            }
            if (type.IsEnum)
            {
                var name = Enum.GetNames(type).FirstOrDefault(x =>
                    string.Equals(x, value, StringComparison.OrdinalIgnoreCase));
                if (name is null)
                {
                    throw new ArgumentException(
                        $"'{value}' is not a valid {type.Name}.");
                }
                return Enum.Parse(type, name);
            }

            return JsonSerializer.Deserialize(value, type)
                ?? throw new ArgumentException(
                    $"The JSON value for {type.Name} was null.");
        }
    }
}
