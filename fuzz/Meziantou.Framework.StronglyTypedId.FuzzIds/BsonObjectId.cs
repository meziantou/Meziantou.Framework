using Meziantou.Framework.Annotations;
using MongoDB.Bson;

namespace Meziantou.Framework.StronglyTypedId.FuzzIds;

[StronglyTypedId<ObjectId>]
public readonly partial struct BsonObjectId;
