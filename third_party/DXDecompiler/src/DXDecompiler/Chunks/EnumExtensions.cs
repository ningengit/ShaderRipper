using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace DXDecompiler.Chunks
{
	public static class EnumExtensions
	{
		private static readonly ConcurrentDictionary<Type, ConcurrentDictionary<Type, Dictionary<Enum, Attribute[]>>> AttributeValues =
			new ConcurrentDictionary<Type, ConcurrentDictionary<Type, Dictionary<Enum, Attribute[]>>>();

		public static string GetDescription(this Enum value, ChunkType chunkType = ChunkType.Unknown)
		{
			return value.GetAttributeValue<DescriptionAttribute, string>((a, v) =>
			{
				var attribute = a.FirstOrDefault(x => x.ChunkType == chunkType);
				if(attribute == null)
					return v.ToString();
				return attribute.Description;
			});
		}

		public static TValue GetAttributeValue<TAttribute, TValue>(this Enum value,
			Func<TAttribute[], Enum, TValue> getValueCallback)
			where TAttribute : Attribute
		{
			Type type = value.GetType();
			var attributeValuesForType = AttributeValues.GetOrAdd(
				type,
				_ => new ConcurrentDictionary<Type, Dictionary<Enum, Attribute[]>>());

			var attributeType = typeof(TAttribute);
			var attributeValues = attributeValuesForType.GetOrAdd(
				attributeType,
				_ => Enum.GetValues(type).Cast<Enum>().Distinct()
					.ToDictionary(x => x, GetAttribute<TAttribute>));

			if(!attributeValues.ContainsKey(value))
				throw new ArgumentException(string.Format("Could not find attribute value for type '{0}' and value '{1}'.", type, value));
			return getValueCallback((TAttribute[])attributeValues[value], value);
		}

		private static Attribute[] GetAttribute<TAttribute>(Enum value)
			where TAttribute : Attribute
		{
			FieldInfo field = value.GetType().GetField(value.ToString());
			return Attribute.GetCustomAttributes(field, typeof(TAttribute));
		}
	}
}